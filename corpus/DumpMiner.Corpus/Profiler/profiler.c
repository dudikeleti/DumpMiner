// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

// A CLR profiler for the corpus scenarios profiler-rewritten-il and profiler-rewritten-il-crash.
//
// It does what an instrumenting profiler does to the methods of
// DumpMiner.Corpus.Scenarios.Instrumentation.InstrumentedMethods: it gives some of them new IL with
// ICorProfilerInfo::SetILFunctionBody when their module loads and others with ReJIT once the program runs, and it adds
// references of its own to the module's metadata. Some of the new bodies are valid; the others hold the mistakes such
// profilers make, which the JIT rejects or, worse, accepts. The scenario reads what the profiler did from
// dumpminer_profiler_report and writes it into the labels, so the dumps come with their ground truth.
//
// It is plain C, with the COM interfaces it uses declared by hand, so that any C compiler builds it without the
// runtime's headers. A vtable slot is named only where the profiler calls or implements it; its index is its position in
// the interface as corprof.idl and cor.h in dotnet/runtime declare it. 64-bit processes only.

#include <stdarg.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#ifdef _WIN32
#define STDCALL __stdcall
#define EXPORT __declspec(dllexport)
#else
#define STDCALL
#define EXPORT __attribute__((visibility("default")))
#endif

typedef int32_t HRESULT;
typedef uint32_t ULONG;
typedef uint32_t DWORD;
typedef int32_t BOOL;
typedef uint32_t mdToken;
typedef uintptr_t ModuleID;
typedef uintptr_t FunctionID;
typedef uintptr_t ClassID;
typedef uintptr_t AssemblyID;
typedef uintptr_t ReJITID;

// The runtime's WCHAR is UTF-16 on every operating system.
typedef uint16_t WCHAR16;

typedef struct GUID
{
    uint32_t data1;
    uint16_t data2;
    uint16_t data3;
    uint8_t data4[8];
} GUID;

#define S_OK ((HRESULT)0)
#define E_FAIL ((HRESULT)0x80004005)
#define E_NOINTERFACE ((HRESULT)0x80004002)
#define CLASS_E_NOAGGREGATION ((HRESULT)0x80040110)
#define CLASS_E_CLASSNOTAVAILABLE ((HRESULT)0x80040111)
#define FAILED(hr) ((hr) < 0)

// {EE577C4D-F797-469E-8F75-E79E198DF7FF}, the CORECLR_PROFILER the scenarios start the runtime with.
static const GUID CLSID_CorpusProfiler = { 0xee577c4d, 0xf797, 0x469e, { 0x8f, 0x75, 0xe7, 0x9e, 0x19, 0x8d, 0xf7, 0xff } };

static const GUID IID_IUnknown = { 0x00000000, 0x0000, 0x0000, { 0xc0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46 } };
static const GUID IID_IClassFactory = { 0x00000001, 0x0000, 0x0000, { 0xc0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46 } };
static const GUID IID_ICorProfilerCallback = { 0x176fbed1, 0xa55c, 0x4796, { 0x98, 0xca, 0xa9, 0xda, 0x0e, 0xf8, 0x83, 0xe7 } };
static const GUID IID_ICorProfilerCallback2 = { 0x8a8cc829, 0xccf2, 0x49fe, { 0xbb, 0xae, 0x0f, 0x02, 0x22, 0x28, 0x07, 0x1a } };
static const GUID IID_ICorProfilerCallback3 = { 0x4fd2ed52, 0x7731, 0x4b8d, { 0x94, 0x69, 0x03, 0xd2, 0xcc, 0x30, 0x86, 0xc5 } };
static const GUID IID_ICorProfilerCallback4 = { 0x7b63b2e3, 0x107d, 0x4d48, { 0xb2, 0xf6, 0xf6, 0x1e, 0x22, 0x94, 0x70, 0xd2 } };
static const GUID IID_ICorProfilerInfo4 = { 0x0d8fdcaa, 0x6257, 0x47bf, { 0xb1, 0xbf, 0x94, 0xda, 0xc8, 0x84, 0x66, 0xee } };
static const GUID IID_IMetaDataImport = { 0x7dac8207, 0xd3ae, 0x4c75, { 0x9b, 0x67, 0x92, 0x80, 0x1a, 0x49, 0x7d, 0x44 } };
static const GUID IID_IMetaDataEmit = { 0xba3fee4c, 0xecb9, 0x4e41, { 0x83, 0xb7, 0x18, 0x3f, 0xa4, 0x1c, 0xd8, 0x59 } };
static const GUID IID_IMetaDataAssemblyEmit = { 0x211ef15b, 0x5317, 0x4438, { 0xb1, 0x96, 0xde, 0xc8, 0x7b, 0x88, 0x76, 0x93 } };

static int SameGuid(const GUID* a, const GUID* b) { return memcmp(a, b, sizeof(GUID)) == 0; }

// A COM object as the runtime sees it: a pointer to a table of functions. A slot is stored as void (*)(void), which C
// allows any function pointer to be cast to and from, and cast back to its real type before a call.
typedef void (*Slot)(void);
typedef struct ComObject
{
    const Slot* vtable;
} ComObject;

#define CALL(object, slot, type) ((type)((object)->vtable[slot]))

// IUnknown, the first three slots of every interface.
enum { QueryInterfaceSlot = 0, AddRefSlot = 1, ReleaseSlot = 2 };

static HRESULT QueryInterface(ComObject* object, const GUID* iid, void** result)
{
    return CALL(object, QueryInterfaceSlot, HRESULT(STDCALL*)(ComObject*, const GUID*, void**))(object, iid, result);
}

static void Release(ComObject* object)
{
    if (object != NULL)
    {
        CALL(object, ReleaseSlot, ULONG(STDCALL*)(ComObject*))(object);
    }
}

// ICorProfilerInfo4 (ICorProfilerInfo, then the methods of each later version).
enum
{
    GetFunctionInfoSlot = 15,
    SetEventMaskSlot = 16,
    GetModuleInfoSlot = 20,
    GetModuleMetaDataSlot = 21,
    GetILFunctionBodyAllocatorSlot = 23,
    SetILFunctionBodySlot = 24,
    RequestReJITSlot = 73,
};

// IMethodMalloc.
enum { AllocSlot = 3 };

// ICorProfilerFunctionControl.
enum { FunctionControlSetILFunctionBodySlot = 4 };

// IMetaDataImport.
enum { FindTypeDefByNameSlot = 9, FindMethodSlot = 27 };

// IMetaDataEmit.
enum { DefineMethodSlot = 10, DefineTypeRefByNameSlot = 12, DefineMemberRefSlot = 14, GetTokenFromSigSlot = 23, DefineUserStringSlot = 28 };

// IMetaDataAssemblyEmit.
enum { DefineAssemblyRefSlot = 4 };

// COR_PRF_MONITOR flags and CorOpenFlags.
enum
{
    MonitorModuleLoads = 0x4,
    MonitorJitCompilation = 0x20,
    EnableReJit = 0x40000,
};
enum { OpenRead = 0x0, OpenWrite = 0x1 };

// CorMethodAttr.
enum { MethodPublic = 0x6, MethodStatic = 0x10, MethodHideBySig = 0x80 };

// ASSEMBLYMETADATA from cor.h.
typedef struct AssemblyMetadata
{
    uint16_t majorVersion;
    uint16_t minorVersion;
    uint16_t buildNumber;
    uint16_t revisionNumber;
    WCHAR16* locale;
    ULONG localeLength;
    DWORD* processors;
    ULONG processorCount;
    void* operatingSystems;
    ULONG operatingSystemCount;
} AssemblyMetadata;

// What the profiler did, and what the runtime told it, read by dumpminer_profiler_report.

#define MAX_BODY 64

typedef enum Replacement
{
    NotReplaced,
    ReplacedAtLoad,
    ReplacedOnReJit,
} Replacement;

typedef struct Method
{
    const char* name;
    Replacement replacement;
    mdToken token;
    uint8_t body[MAX_BODY];
    ULONG bodySize;

    // SetILFunctionBody at load, or ICorProfilerFunctionControl::SetILFunctionBody for ReJIT.
    HRESULT replaced;
    BOOL replacedCalled;

    // Where the IL set at load lives: the runtime keeps the profiler's allocation.
    const uint8_t* ilAddress;

    HRESULT jitted;
    BOOL jittedSeen;
    ReJITID rejitId;
    HRESULT rejitted;
    BOOL rejittedSeen;
    HRESULT rejitError;
    BOOL rejitErrorSeen;
} Method;

enum
{
    Replaced,
    Rejitted,
    RejitBroken,
    TriggerRejit,
    StackUnderflow,
    MaxStackTooSmall,
    StackNotEmptyAtRet,
    WrongReturnType,
    WrongArgType,
    ValidEH,
    BadEHOverlap,
    BadEHBounds,
    BadLocalSig,
    BranchIntoInstruction,
    NewTokens,
    MissingType,
    MissingMethod,
    NewCatchType,
    NewLocals,
    NewMethod,
    BranchOutOfTry,
    ParkedWrongArgType,
    MethodCount,
};

static Method methods[MethodCount] = {
    [Replaced] = { .name = "Replaced", .replacement = ReplacedAtLoad },
    [Rejitted] = { .name = "Rejitted", .replacement = ReplacedOnReJit },
    [RejitBroken] = { .name = "RejitBroken", .replacement = ReplacedOnReJit },
    [TriggerRejit] = { .name = "TriggerRejit", .replacement = NotReplaced },
    [StackUnderflow] = { .name = "StackUnderflow", .replacement = ReplacedAtLoad },
    [MaxStackTooSmall] = { .name = "MaxStackTooSmall", .replacement = ReplacedAtLoad },
    [StackNotEmptyAtRet] = { .name = "StackNotEmptyAtRet", .replacement = ReplacedAtLoad },
    [WrongReturnType] = { .name = "WrongReturnType", .replacement = ReplacedAtLoad },
    [WrongArgType] = { .name = "WrongArgType", .replacement = ReplacedAtLoad },
    [ValidEH] = { .name = "ValidEH", .replacement = ReplacedAtLoad },
    [BadEHOverlap] = { .name = "BadEHOverlap", .replacement = ReplacedAtLoad },
    [BadEHBounds] = { .name = "BadEHBounds", .replacement = ReplacedAtLoad },
    [BadLocalSig] = { .name = "BadLocalSig", .replacement = ReplacedAtLoad },
    [BranchIntoInstruction] = { .name = "BranchIntoInstruction", .replacement = ReplacedAtLoad },
    [NewTokens] = { .name = "NewTokens", .replacement = ReplacedAtLoad },
    [MissingType] = { .name = "MissingType", .replacement = ReplacedAtLoad },
    [MissingMethod] = { .name = "MissingMethod", .replacement = ReplacedAtLoad },
    [NewCatchType] = { .name = "NewCatchType", .replacement = ReplacedAtLoad },
    [NewLocals] = { .name = "NewLocals", .replacement = ReplacedAtLoad },
    [NewMethod] = { .name = "NewMethod", .replacement = ReplacedAtLoad },
    [BranchOutOfTry] = { .name = "BranchOutOfTry", .replacement = ReplacedAtLoad },
    [ParkedWrongArgType] = { .name = "ParkedWrongArgType", .replacement = ReplacedAtLoad },
};

// A method the profiler adds to the type: the module's file has no row for it, so the report lists it as a reference.
static Method addedMethod = { .name = "AddedByProfiler", .replacement = ReplacedAtLoad };

// The references the profiler adds to the module's metadata; the new bodies use them.
typedef struct Reference
{
    const char* table;
    const char* name;
    mdToken parent;
    const uint8_t* signature;
    ULONG signatureSize;
    mdToken token;
    HRESULT defined;
} Reference;

static const uint8_t InstanceInt32[] = { 0x20, 0x00, 0x08 }; // HASTHIS, no parameters, int32
static const uint8_t InstanceVoid[] = { 0x20, 0x00, 0x01 }; // HASTHIS, no parameters, void
static const uint8_t StaticVoid[] = { 0x00, 0x00, 0x01 }; // DEFAULT, no parameters, void
static const uint8_t StaticInt32OfInt32[] = { 0x00, 0x01, 0x08, 0x08 }; // DEFAULT, one parameter, int32, int32

// LOCAL_SIG of an int32 and an int32[][][]: the runtime returns the token of an equal signature where the module has one,
// so this is one that the program does not use.
static const uint8_t Int32AndArrays[] = { 0x07, 0x02, 0x08, 0x1d, 0x1d, 0x1d, 0x08 };

// System.Private.CoreLib's public key token.
static const uint8_t CoreLibKeyToken[] = { 0x7c, 0xec, 0x85, 0xd7, 0xbe, 0xa7, 0x79, 0x8e };

enum
{
    CoreLib,
    StringType,
    GetLength,
    GetCount,
    TracerType,
    TracerEnter,
    EventType,
    EventWait,
    ExceptionType,
    LocalsSignature,
    AddedMethod,
    Text,
    ReferenceCount,
};

static Reference references[ReferenceCount] = {
    // The module references System.Runtime, never System.Private.CoreLib: everything below is new.
    [CoreLib] = { .table = "AssemblyRef", .name = "System.Private.CoreLib" },
    [StringType] = { .table = "TypeRef", .name = "System.String" },
    [GetLength] = { .table = "MemberRef", .name = "get_Length", .signature = InstanceInt32, .signatureSize = sizeof InstanceInt32 },
    // String has no Count property: a call to it throws MissingMethodException.
    [GetCount] = { .table = "MemberRef", .name = "get_Count", .signature = InstanceInt32, .signatureSize = sizeof InstanceInt32 },
    // No such type exists: a call to its method throws TypeLoadException.
    [TracerType] = { .table = "TypeRef", .name = "DumpMiner.Instrumentation.Tracer" },
    [TracerEnter] = { .table = "MemberRef", .name = "Enter", .signature = StaticVoid, .signatureSize = sizeof StaticVoid },
    [EventType] = { .table = "TypeRef", .name = "System.Threading.ManualResetEventSlim" },
    [EventWait] = { .table = "MemberRef", .name = "Wait", .signature = InstanceVoid, .signatureSize = sizeof InstanceVoid },
    [ExceptionType] = { .table = "TypeRef", .name = "System.Exception" },
    [LocalsSignature] = { .table = "StandAloneSig", .name = "(int32, int32[][][])", .signature = Int32AndArrays, .signatureSize = sizeof Int32AndArrays },
    [AddedMethod] = { .table = "MethodDef", .name = "AddedByProfiler", .signature = StaticInt32OfInt32, .signatureSize = sizeof StaticInt32OfInt32 },
    [Text] = { .table = "UserString", .name = "inserted-by-profiler" },
};

static struct
{
    ComObject* info;
    HRESULT initialized;
    BOOL initializeSeen;
    ModuleID module;
    char modulePath[512];
    mdToken type;
    HRESULT rejitRequested;
    BOOL rejitRequestedSeen;
    char failure[256];
} state;

static void Fail(const char* what, const char* name, HRESULT hr)
{
    if (state.failure[0] == '\0')
    {
        snprintf(state.failure, sizeof state.failure, "%s %s failed with 0x%08x", what, name, (unsigned)hr);
    }
}

static void Widen(const char* text, WCHAR16* wide, size_t capacity)
{
    size_t i = 0;
    for (; text[i] != '\0' && i + 1 < capacity; i++)
    {
        wide[i] = (WCHAR16)(unsigned char)text[i];
    }

    wide[i] = 0;
}

static Method* MethodByToken(mdToken token)
{
    for (int i = 0; i < MethodCount; i++)
    {
        if (methods[i].token == token && token != 0)
        {
            return &methods[i];
        }
    }

    return NULL;
}

// IL method bodies (ECMA-335 II.25.4).

typedef struct Code
{
    uint8_t bytes[MAX_BODY];
    size_t size;
} Code;

static void Put(Code* code, size_t count, const uint8_t* bytes)
{
    memcpy(code->bytes + code->size, bytes, count);
    code->size += count;
}

static void PutToken(Code* code, mdToken token)
{
    for (int i = 0; i < 4; i++)
    {
        code->bytes[code->size++] = (uint8_t)(token >> (8 * i));
    }
}

#define PUT(code, ...) Put((code), sizeof((const uint8_t[]){ __VA_ARGS__ }), (const uint8_t[]){ __VA_ARGS__ })

static void Tiny(Method* method, const Code* code)
{
    method->body[0] = (uint8_t)((code->size << 2) | 0x2);
    memcpy(method->body + 1, code->bytes, code->size);
    method->bodySize = (ULONG)(code->size + 1);
}

typedef struct Clause
{
    uint16_t flags;
    uint16_t tryOffset;
    uint8_t tryLength;
    uint16_t handlerOffset;
    uint8_t handlerLength;
    mdToken type;
} Clause;

enum { CatchClause = 0x0, FinallyClause = 0x2 };

static void Put16(uint8_t* at, uint16_t value)
{
    at[0] = (uint8_t)value;
    at[1] = (uint8_t)(value >> 8);
}

static void Put32(uint8_t* at, uint32_t value)
{
    for (int i = 0; i < 4; i++)
    {
        at[i] = (uint8_t)(value >> (8 * i));
    }
}

// A fat header of three 4-byte words, the code, and at most one small exception clause in a section aligned to 4 bytes.
static void Fat(Method* method, uint16_t maxStack, mdToken localSignature, BOOL initLocals, const Code* code, const Clause* clause)
{
    uint8_t* body = method->body;
    Put16(body, (uint16_t)((3 << 12) | 0x3 | (clause != NULL ? 0x8 : 0) | (initLocals ? 0x10 : 0)));
    Put16(body + 2, maxStack);
    Put32(body + 4, (uint32_t)code->size);
    Put32(body + 8, localSignature);
    memcpy(body + 12, code->bytes, code->size);
    size_t size = 12 + code->size;
    if (clause != NULL)
    {
        while (size % 4 != 0)
        {
            body[size++] = 0;
        }

        body[size++] = 0x1; // CorILMethod_Sect_EHTable, small
        body[size++] = 4 + 12;
        Put16(body + size, 0);
        size += 2;
        Put16(body + size, clause->flags);
        Put16(body + size + 2, clause->tryOffset);
        body[size + 4] = clause->tryLength;
        Put16(body + size + 5, clause->handlerOffset);
        body[size + 7] = clause->handlerLength;
        Put32(body + size + 8, clause->type);
        size += 12;
    }

    method->bodySize = (ULONG)size;
}

static void BuildBodies(void)
{
    Code code = { { 0 }, 0 };

    // x + 100.
    PUT(&code, 0x02, 0x1f, 100, 0x58, 0x2a);
    Tiny(&methods[Replaced], &code);

    // x + 200.
    code.size = 0;
    PUT(&code, 0x02, 0x20, 200, 0, 0, 0, 0x58, 0x2a);
    Tiny(&methods[Rejitted], &code);

    // ldarg.0; add; ret: add needs two values.
    code.size = 0;
    PUT(&code, 0x02, 0x58, 0x2a);
    Tiny(&methods[RejitBroken], &code);
    Tiny(&methods[StackUnderflow], &code);

    // ldarg.0; ldc.i4.5; add; ret with a maximum stack of 1.
    code.size = 0;
    PUT(&code, 0x02, 0x1b, 0x58, 0x2a);
    Fat(&methods[MaxStackTooSmall], 1, 0, 0, &code, NULL);

    // ldarg.0; ldarg.0; ret: a value is left on the stack.
    code.size = 0;
    PUT(&code, 0x02, 0x02, 0x2a);
    Tiny(&methods[StackNotEmptyAtRet], &code);

    // ldarg.0; ret from a method that returns object: an int32 returned as a reference.
    code.size = 0;
    PUT(&code, 0x02, 0x2a);
    Tiny(&methods[WrongReturnType], &code);

    // ldarg.0; callvirt String::get_Length; ret: an int32 as the string's this.
    code.size = 0;
    PUT(&code, 0x02, 0x6f);
    PutToken(&code, references[GetLength].token);
    PUT(&code, 0x2a);
    Tiny(&methods[WrongArgType], &code);

    // nop; leave.s 5 | nop; endfinally | ldarg.0; ret. Valid: try [0, 3), finally [3, 5). Broken: the finally starts
    // inside the try, or ends past the code.
    code.size = 0;
    PUT(&code, 0x00, 0xde, 0x02, 0x00, 0xdc, 0x02, 0x2a);
    Clause valid = { FinallyClause, 0, 3, 3, 2, 0 };
    Clause overlap = { FinallyClause, 0, 3, 1, 4, 0 };
    Clause outOfBounds = { FinallyClause, 0, 3, 3, 40, 0 };
    Fat(&methods[ValidEH], 1, 0, 0, &code, &valid);
    Fat(&methods[BadEHOverlap], 1, 0, 0, &code, &overlap);
    Fat(&methods[BadEHBounds], 1, 0, 0, &code, &outOfBounds);

    // ldarg.0; stloc.0; ldloc.0; ret with a local signature token past the end of the StandAloneSig table.
    code.size = 0;
    PUT(&code, 0x02, 0x0a, 0x06, 0x2a);
    Fat(&methods[BadLocalSig], 1, 0x11ffffff, 1, &code, NULL);

    // ldarg.0; br.s 1; ldc.i4.s 42; add; ret: the branch lands on the operand of ldc.i4.s.
    code.size = 0;
    PUT(&code, 0x02, 0x2b, 0x01, 0x1f, 0x2a, 0x58, 0x2a);
    Tiny(&methods[BranchIntoInstruction], &code);

    // ldstr "inserted-by-profiler"; callvirt String::get_Length; ldarg.0; add; ret, through the profiler's tokens.
    code.size = 0;
    PUT(&code, 0x72);
    PutToken(&code, references[Text].token);
    PUT(&code, 0x6f);
    PutToken(&code, references[GetLength].token);
    PUT(&code, 0x02, 0x58, 0x2a);
    Tiny(&methods[NewTokens], &code);

    // call Tracer::Enter; ldarg.0; ret: Tracer does not exist.
    code.size = 0;
    PUT(&code, 0x28);
    PutToken(&code, references[TracerEnter].token);
    PUT(&code, 0x02, 0x2a);
    Tiny(&methods[MissingType], &code);

    // ldstr; callvirt String::get_Count; ldarg.0; add; ret: String has no get_Count.
    code.size = 0;
    PUT(&code, 0x72);
    PutToken(&code, references[Text].token);
    PUT(&code, 0x6f);
    PutToken(&code, references[GetCount].token);
    PUT(&code, 0x02, 0x58, 0x2a);
    Tiny(&methods[MissingMethod], &code);

    // ldnull; throw | pop; leave.s 5 | ldarg.0; ldc.i4.s 30; add; ret: try [0, 2), catch [2, 5) of the profiler's reference
    // to Exception. Nothing but the clause uses a token the profiler added.
    code.size = 0;
    PUT(&code, 0x14, 0x7a, 0x26, 0xde, 0x00, 0x02, 0x1f, 30, 0x58, 0x2a);
    Clause catches = { CatchClause, 0, 2, 2, 3, references[ExceptionType].token };
    Fat(&methods[NewCatchType], 2, 0, 0, &code, &catches);

    // ldstr "inserted-by-profiler"; callvirt String::get_Length; pop; br.s 16 | pop; leave.s 16 | ldarg.0; ret: try [0, 13),
    // the same catch [13, 16). A branch leaves the try, where only leave may, after a call through an added token.
    code.size = 0;
    PUT(&code, 0x72);
    PutToken(&code, references[Text].token);
    PUT(&code, 0x6f);
    PutToken(&code, references[GetLength].token);
    PUT(&code, 0x26, 0x2b, 0x03, 0x26, 0xde, 0x00, 0x02, 0x2a);
    Clause left = { CatchClause, 0, 13, 13, 3, references[ExceptionType].token };
    Fat(&methods[BranchOutOfTry], 1, 0, 0, &code, &left);

    // ldarg.0; stloc.0; ldloc.0; ldc.i4.s 40; add; ret, with the profiler's signature of the local variables.
    code.size = 0;
    PUT(&code, 0x02, 0x0a, 0x06, 0x1f, 40, 0x58, 0x2a);
    Fat(&methods[NewLocals], 2, references[LocalsSignature].token, 1, &code, NULL);

    // ldarg.0; call AddedByProfiler; ret, and AddedByProfiler: x + 50.
    code.size = 0;
    PUT(&code, 0x02, 0x28);
    PutToken(&code, references[AddedMethod].token);
    PUT(&code, 0x2a);
    Tiny(&methods[NewMethod], &code);
    code.size = 0;
    PUT(&code, 0x02, 0x1f, 50, 0x58, 0x2a);
    Tiny(&addedMethod, &code);

    // ldarg.1; callvirt ManualResetEventSlim::Wait; ldarg.0; callvirt String::get_Length; ret: the JIT accepts it, and
    // the thread waits before it reaches the int32 it passes as a string.
    code.size = 0;
    PUT(&code, 0x03, 0x6f);
    PutToken(&code, references[EventWait].token);
    PUT(&code, 0x02, 0x6f);
    PutToken(&code, references[GetLength].token);
    PUT(&code, 0x2a);
    Tiny(&methods[ParkedWrongArgType], &code);
}

// The profiler.

static ComObject profiler;
static ComObject classFactory;

static HRESULT STDCALL ProfilerQueryInterface(ComObject* self, const GUID* iid, void** result)
{
    if (SameGuid(iid, &IID_IUnknown) || SameGuid(iid, &IID_ICorProfilerCallback) || SameGuid(iid, &IID_ICorProfilerCallback2)
        || SameGuid(iid, &IID_ICorProfilerCallback3) || SameGuid(iid, &IID_ICorProfilerCallback4))
    {
        *result = self;
        return S_OK;
    }

    *result = NULL;
    return E_NOINTERFACE;
}

// One static object: nothing to count or free.
static ULONG STDCALL StaticAddRef(ComObject* self)
{
    (void)self;
    return 1;
}

static ULONG STDCALL StaticRelease(ComObject* self)
{
    (void)self;
    return 1;
}

// Every callback the profiler does not use. Each 64-bit calling convention the runtime runs on passes the first
// arguments in registers and leaves the stack to the caller, so one function that reads none of them serves every
// signature.
static HRESULT STDCALL Ignore(ComObject* self)
{
    (void)self;
    return S_OK;
}

static HRESULT STDCALL Initialize(ComObject* self, ComObject* infoUnknown)
{
    (void)self;
    state.initializeSeen = 1;
    void* info = NULL;
    HRESULT hr = QueryInterface(infoUnknown, &IID_ICorProfilerInfo4, &info);
    if (FAILED(hr))
    {
        state.initialized = hr;
        return hr;
    }

    state.info = info;
    state.initialized = CALL(state.info, SetEventMaskSlot, HRESULT(STDCALL*)(ComObject*, DWORD))(
        state.info, MonitorModuleLoads | MonitorJitCompilation | EnableReJit);
    return state.initialized;
}

static BOOL IsCorpusModule(const WCHAR16* path, ULONG length)
{
    static const char Name[] = "DumpMiner.Corpus.dll";
    const size_t nameLength = sizeof Name - 1;

    // The length counts the terminating zero.
    size_t pathLength = length > 0 ? length - 1 : 0;
    if (pathLength <= nameLength)
    {
        return 0;
    }

    WCHAR16 separator = path[pathLength - nameLength - 1];
    if (separator != '/' && separator != '\\')
    {
        return 0;
    }

    for (size_t i = 0; i < nameLength; i++)
    {
        if (path[pathLength - nameLength + i] != (WCHAR16)Name[i])
        {
            return 0;
        }
    }

    return 1;
}

static void DefineReferences(ComObject* emit, ComObject* assemblyEmit)
{
    WCHAR16 name[128];
    AssemblyMetadata version = { 0 };

    Widen(references[CoreLib].name, name, 128);
    references[CoreLib].defined = CALL(assemblyEmit, DefineAssemblyRefSlot,
        HRESULT(STDCALL*)(ComObject*, const void*, ULONG, const WCHAR16*, const AssemblyMetadata*, const void*, ULONG, DWORD, mdToken*))(
        assemblyEmit, CoreLibKeyToken, sizeof CoreLibKeyToken, name, &version, NULL, 0, 0, &references[CoreLib].token);

    static const int types[] = { StringType, TracerType, EventType, ExceptionType };
    for (size_t i = 0; i < sizeof types / sizeof types[0]; i++)
    {
        Reference* type = &references[types[i]];
        type->parent = references[CoreLib].token;
        Widen(type->name, name, 128);
        type->defined = CALL(emit, DefineTypeRefByNameSlot, HRESULT(STDCALL*)(ComObject*, mdToken, const WCHAR16*, mdToken*))(
            emit, type->parent, name, &type->token);
    }

    static const int members[][2] = { { GetLength, StringType }, { GetCount, StringType }, { TracerEnter, TracerType }, { EventWait, EventType } };
    for (size_t i = 0; i < sizeof members / sizeof members[0]; i++)
    {
        Reference* member = &references[members[i][0]];
        member->parent = references[members[i][1]].token;
        Widen(member->name, name, 128);
        member->defined = CALL(emit, DefineMemberRefSlot,
            HRESULT(STDCALL*)(ComObject*, mdToken, const WCHAR16*, const uint8_t*, ULONG, mdToken*))(
            emit, member->parent, name, member->signature, member->signatureSize, &member->token);
    }

    Reference* locals = &references[LocalsSignature];
    locals->defined = CALL(emit, GetTokenFromSigSlot, HRESULT(STDCALL*)(ComObject*, const uint8_t*, ULONG, mdToken*))(
        emit, locals->signature, locals->signatureSize, &locals->token);

    Reference* added = &references[AddedMethod];
    added->parent = state.type;
    Widen(added->name, name, 128);
    added->defined = CALL(emit, DefineMethodSlot,
        HRESULT(STDCALL*)(ComObject*, mdToken, const WCHAR16*, DWORD, const uint8_t*, ULONG, ULONG, DWORD, mdToken*))(
        emit, added->parent, name, MethodPublic | MethodStatic | MethodHideBySig, added->signature, added->signatureSize, 0, 0, &added->token);
    addedMethod.token = added->token;

    Widen(references[Text].name, name, 128);
    references[Text].defined = CALL(emit, DefineUserStringSlot, HRESULT(STDCALL*)(ComObject*, const WCHAR16*, ULONG, mdToken*))(
        emit, name, (ULONG)strlen(references[Text].name), &references[Text].token);

    for (int i = 0; i < ReferenceCount; i++)
    {
        if (FAILED(references[i].defined))
        {
            Fail("Defining", references[i].name, references[i].defined);
        }
    }
}

static void SetBody(ModuleID module, ComObject* allocator, Method* method)
{
    uint8_t* memory = CALL(allocator, AllocSlot, uint8_t*(STDCALL*)(ComObject*, ULONG))(allocator, method->bodySize);
    if (memory == NULL)
    {
        Fail("Alloc for", method->name, E_FAIL);
        return;
    }

    memcpy(memory, method->body, method->bodySize);
    method->ilAddress = memory;
    method->replaced = CALL(state.info, SetILFunctionBodySlot, HRESULT(STDCALL*)(ComObject*, ModuleID, mdToken, const uint8_t*))(
        state.info, module, method->token, memory);
    method->replacedCalled = 1;
    if (FAILED(method->replaced))
    {
        Fail("SetILFunctionBody", method->name, method->replaced);
    }
}

static void ReplaceAtLoad(ModuleID module)
{
    ComObject* allocator = NULL;
    HRESULT hr = CALL(state.info, GetILFunctionBodyAllocatorSlot, HRESULT(STDCALL*)(ComObject*, ModuleID, ComObject**))(
        state.info, module, &allocator);
    if (FAILED(hr))
    {
        Fail("GetILFunctionBodyAllocator", "", hr);
        return;
    }

    for (int i = 0; i < MethodCount; i++)
    {
        if (methods[i].replacement == ReplacedAtLoad && methods[i].token != 0)
        {
            SetBody(module, allocator, &methods[i]);
        }
    }

    if (addedMethod.token != 0)
    {
        SetBody(module, allocator, &addedMethod);
    }

    Release(allocator);
}

static HRESULT STDCALL ModuleLoadFinished(ComObject* self, ModuleID module, HRESULT status)
{
    (void)self;
    WCHAR16 path[512];
    ULONG length = 0;
    const uint8_t* base = NULL;
    AssemblyID assembly = 0;
    if (FAILED(status) || state.module != 0
        || FAILED(CALL(state.info, GetModuleInfoSlot, HRESULT(STDCALL*)(ComObject*, ModuleID, const uint8_t**, ULONG, ULONG*, WCHAR16*, AssemblyID*))(
            state.info, module, &base, 512, &length, path, &assembly))
        || !IsCorpusModule(path, length))
    {
        return S_OK;
    }

    state.module = module;
    for (ULONG i = 0; i + 1 < length && i + 1 < sizeof state.modulePath; i++)
    {
        state.modulePath[i] = (char)path[i];
    }

    ComObject* import = NULL;
    ComObject* emit = NULL;
    ComObject* assemblyEmit = NULL;
    HRESULT hr = CALL(state.info, GetModuleMetaDataSlot, HRESULT(STDCALL*)(ComObject*, ModuleID, DWORD, const GUID*, ComObject**))(
        state.info, module, OpenRead | OpenWrite, &IID_IMetaDataImport, &import);
    if (FAILED(hr))
    {
        Fail("GetModuleMetaData", "", hr);
        return S_OK;
    }

    if (FAILED(hr = QueryInterface(import, &IID_IMetaDataEmit, (void**)&emit))
        || FAILED(hr = QueryInterface(import, &IID_IMetaDataAssemblyEmit, (void**)&assemblyEmit)))
    {
        Fail("QueryInterface", "IMetaDataEmit", hr);
    }
    else
    {
        WCHAR16 name[128];
        Widen("DumpMiner.Corpus.Scenarios.Instrumentation.InstrumentedMethods", name, 128);
        hr = CALL(import, FindTypeDefByNameSlot, HRESULT(STDCALL*)(ComObject*, const WCHAR16*, mdToken, mdToken*))(import, name, 0, &state.type);
        if (FAILED(hr))
        {
            Fail("FindTypeDefByName", "InstrumentedMethods", hr);
        }
        else
        {
            for (int i = 0; i < MethodCount; i++)
            {
                Widen(methods[i].name, name, 128);
                hr = CALL(import, FindMethodSlot, HRESULT(STDCALL*)(ComObject*, mdToken, const WCHAR16*, const uint8_t*, ULONG, mdToken*))(
                    import, state.type, name, NULL, 0, &methods[i].token);
                if (FAILED(hr))
                {
                    Fail("FindMethod", methods[i].name, hr);
                }
            }

            DefineReferences(emit, assemblyEmit);
            BuildBodies();
            ReplaceAtLoad(module);
        }
    }

    Release(assemblyEmit);
    Release(emit);
    Release(import);
    return S_OK;
}

static Method* MethodOfFunction(FunctionID function)
{
    ClassID type = 0;
    ModuleID module = 0;
    mdToken token = 0;
    if (state.module == 0
        || FAILED(CALL(state.info, GetFunctionInfoSlot, HRESULT(STDCALL*)(ComObject*, FunctionID, ClassID*, ModuleID*, mdToken*))(
            state.info, function, &type, &module, &token))
        || module != state.module)
    {
        return NULL;
    }

    return MethodByToken(token);
}

static HRESULT STDCALL JITCompilationFinished(ComObject* self, FunctionID function, HRESULT status, BOOL safeToBlock)
{
    (void)self;
    (void)safeToBlock;
    Method* method = MethodOfFunction(function);
    if (method == NULL)
    {
        return S_OK;
    }

    method->jitted = status;
    method->jittedSeen = 1;

    // The program calls TriggerRejit once, after it has run the methods ReJIT replaces: their new IL applies from their
    // next call. TriggerRejit is compiled once, on the thread that calls it.
    if (method == &methods[TriggerRejit] && !state.rejitRequestedSeen)
    {
        ModuleID modules[2] = { state.module, state.module };
        mdToken tokens[2] = { methods[Rejitted].token, methods[RejitBroken].token };
        state.rejitRequested = CALL(state.info, RequestReJITSlot, HRESULT(STDCALL*)(ComObject*, ULONG, ModuleID*, mdToken*))(
            state.info, 2, modules, tokens);
        state.rejitRequestedSeen = 1;
        if (FAILED(state.rejitRequested))
        {
            Fail("RequestReJIT", "", state.rejitRequested);
        }
    }

    return S_OK;
}

static HRESULT STDCALL ReJITCompilationStarted(ComObject* self, FunctionID function, ReJITID rejitId, BOOL safeToBlock)
{
    (void)self;
    (void)safeToBlock;
    Method* method = MethodOfFunction(function);
    if (method != NULL)
    {
        method->rejitId = rejitId;
    }

    return S_OK;
}

static HRESULT STDCALL GetReJITParameters(ComObject* self, ModuleID module, mdToken token, ComObject* control)
{
    (void)self;
    Method* method = module == state.module ? MethodByToken(token) : NULL;
    if (method == NULL || method->replacement != ReplacedOnReJit)
    {
        return S_OK;
    }

    method->replaced = CALL(control, FunctionControlSetILFunctionBodySlot, HRESULT(STDCALL*)(ComObject*, ULONG, const uint8_t*))(
        control, method->bodySize, method->body);
    method->replacedCalled = 1;
    if (FAILED(method->replaced))
    {
        Fail("ICorProfilerFunctionControl::SetILFunctionBody", method->name, method->replaced);
    }

    return S_OK;
}

static HRESULT STDCALL ReJITCompilationFinished(ComObject* self, FunctionID function, ReJITID rejitId, HRESULT status, BOOL safeToBlock)
{
    (void)self;
    (void)rejitId;
    (void)safeToBlock;
    Method* method = MethodOfFunction(function);
    if (method != NULL)
    {
        method->rejitted = status;
        method->rejittedSeen = 1;
    }

    return S_OK;
}

static HRESULT STDCALL ReJITError(ComObject* self, ModuleID module, mdToken token, FunctionID function, HRESULT status)
{
    (void)self;
    (void)function;
    Method* method = module == state.module ? MethodByToken(token) : NULL;
    if (method != NULL)
    {
        method->rejitError = status;
        method->rejitErrorSeen = 1;
    }

    return S_OK;
}

// ICorProfilerCallback4: ICorProfilerCallback's 69 methods after IUnknown's 3, then 5 of ICorProfilerCallback2, 6 of
// ICorProfilerCallback3 and 6 of ICorProfilerCallback4.
enum
{
    InitializeSlot = 3,
    ModuleLoadFinishedSlot = 14,
    JITCompilationFinishedSlot = 24,
    ReJITCompilationStartedSlot = 83,
    GetReJITParametersSlot = 84,
    ReJITCompilationFinishedSlot = 85,
    ReJITErrorSlot = 86,
    CallbackSlotCount = 89,
};

static Slot callbacks[CallbackSlotCount];

// IClassFactory.

static HRESULT STDCALL FactoryQueryInterface(ComObject* self, const GUID* iid, void** result)
{
    if (SameGuid(iid, &IID_IUnknown) || SameGuid(iid, &IID_IClassFactory))
    {
        *result = self;
        return S_OK;
    }

    *result = NULL;
    return E_NOINTERFACE;
}

static HRESULT STDCALL CreateInstance(ComObject* self, ComObject* outer, const GUID* iid, void** result)
{
    (void)self;
    *result = NULL;
    if (outer != NULL)
    {
        return CLASS_E_NOAGGREGATION;
    }

    return ProfilerQueryInterface(&profiler, iid, result);
}

static HRESULT STDCALL LockServer(ComObject* self, BOOL lock)
{
    (void)self;
    (void)lock;
    return S_OK;
}

static const Slot factoryVtable[] = {
    (Slot)FactoryQueryInterface,
    (Slot)StaticAddRef,
    (Slot)StaticRelease,
    (Slot)CreateInstance,
    (Slot)LockServer,
};

EXPORT HRESULT STDCALL DllGetClassObject(const GUID* clsid, const GUID* iid, void** result)
{
    *result = NULL;
    if (!SameGuid(clsid, &CLSID_CorpusProfiler))
    {
        return CLASS_E_CLASSNOTAVAILABLE;
    }

    for (int i = 0; i < CallbackSlotCount; i++)
    {
        callbacks[i] = (Slot)Ignore;
    }

    callbacks[QueryInterfaceSlot] = (Slot)ProfilerQueryInterface;
    callbacks[AddRefSlot] = (Slot)StaticAddRef;
    callbacks[ReleaseSlot] = (Slot)StaticRelease;
    callbacks[InitializeSlot] = (Slot)Initialize;
    callbacks[ModuleLoadFinishedSlot] = (Slot)ModuleLoadFinished;
    callbacks[JITCompilationFinishedSlot] = (Slot)JITCompilationFinished;
    callbacks[ReJITCompilationStartedSlot] = (Slot)ReJITCompilationStarted;
    callbacks[GetReJITParametersSlot] = (Slot)GetReJITParameters;
    callbacks[ReJITCompilationFinishedSlot] = (Slot)ReJITCompilationFinished;
    callbacks[ReJITErrorSlot] = (Slot)ReJITError;
    profiler.vtable = callbacks;
    classFactory.vtable = factoryVtable;
    return FactoryQueryInterface(&classFactory, iid, result);
}

// The report: what the profiler did, as JSON. Every name in it is one of the profiler's own, which need no escaping.

static char report[32 * 1024];
static size_t reportLength;

static void Write(const char* format, ...)
{
    va_list arguments;
    va_start(arguments, format);
    int written = vsnprintf(report + reportLength, sizeof report - reportLength, format, arguments);
    va_end(arguments);
    if (written > 0)
    {
        reportLength += (size_t)written;
        if (reportLength >= sizeof report)
        {
            reportLength = sizeof report - 1;
        }
    }
}

static void WriteStatus(const char* name, BOOL seen, HRESULT status)
{
    if (seen)
    {
        Write(",\"%s\":%ld", name, (long)status);
    }
    else
    {
        Write(",\"%s\":null", name);
    }
}

static const char* ReplacementName(Replacement replacement)
{
    switch (replacement)
    {
        case ReplacedAtLoad:
            return "set-il-function-body";
        case ReplacedOnReJit:
            return "rejit";
        default:
            return "none";
    }
}

// Called by the scenario once it has run the methods. The text stays valid until the next call.
EXPORT const char* STDCALL dumpminer_profiler_report(void)
{
    reportLength = 0;
    Write("{\"profiler\":\"dumpminer-corpus-profiler\"");
    WriteStatus("initialized", state.initializeSeen, state.initialized);
    Write(",\"modulePath\":");
    if (state.module != 0)
    {
        Write("\"");
        for (const char* c = state.modulePath; *c != '\0'; c++)
        {
            Write(*c == '\\' || *c == '"' ? "\\%c" : "%c", *c);
        }

        Write("\"");
    }
    else
    {
        Write("null");
    }

    Write(",\"failure\":");
    Write(state.failure[0] != '\0' ? "\"%s\"" : "null", state.failure);
    Write(",\"type\":%lu", (unsigned long)state.type);
    WriteStatus("rejitRequested", state.rejitRequestedSeen, state.rejitRequested);
    Write(",\"references\":[");
    for (int i = 0; i < ReferenceCount; i++)
    {
        const Reference* reference = &references[i];
        Write("%s{\"table\":\"%s\",\"name\":\"%s\",\"token\":%lu,\"parent\":%lu,\"signature\":\"", i == 0 ? "" : ",", reference->table,
            reference->name, (unsigned long)reference->token, (unsigned long)reference->parent);
        for (ULONG b = 0; b < reference->signatureSize; b++)
        {
            Write("%02x", reference->signature[b]);
        }

        Write("\",\"defined\":%ld}", (long)reference->defined);
    }

    Write("],\"methods\":[");
    for (int i = 0; i < MethodCount; i++)
    {
        const Method* method = &methods[i];
        Write("%s{\"name\":\"%s\",\"token\":%lu,\"replacement\":\"%s\",\"il\":\"", i == 0 ? "" : ",", method->name,
            (unsigned long)method->token, ReplacementName(method->replacement));
        for (ULONG b = 0; b < method->bodySize; b++)
        {
            Write("%02x", method->body[b]);
        }

        Write("\",\"ilAddress\":%llu", (unsigned long long)(uintptr_t)method->ilAddress);
        WriteStatus("replaced", method->replacedCalled, method->replaced);
        WriteStatus("jitted", method->jittedSeen, method->jitted);
        Write(",\"rejitId\":%llu", (unsigned long long)method->rejitId);
        WriteStatus("rejitted", method->rejittedSeen, method->rejitted);
        WriteStatus("rejitError", method->rejitErrorSeen, method->rejitError);
        Write("}");
    }

    Write("]}");
    return report;
}
