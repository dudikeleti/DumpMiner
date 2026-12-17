// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Native;

namespace DumpMiner.Tests.Native;

/// <summary>
/// C++ names that compilers encode in symbols, made readable as native debuggers show a frame's function: qualified,
/// without parameter types, template arguments as &lt;…&gt;. The expected names are those of c++filt and llvm-undname
/// without parameters; a name this reader does not fully understand stays as recorded.
/// </summary>
public sealed class NativeSymbolNamesTests
{
    [Theory]
    [InlineData("_ZN3WKS7gc_heap18mark_object_simpleEPPhi", "WKS::gc_heap::mark_object_simple")]
    [InlineData("_ZN4llvm4User7setNameERKNS_5TwineE", "llvm::User::setName")]
    [InlineData("_ZNK4llvm5Value7getNameEv", "llvm::Value::getName")]
    [InlineData("_ZN6icu_747UMemorynwEm", "icu_74::UMemory::operator new")]
    [InlineData("_ZN6icu_747UMemorydaEPv", "icu_74::UMemory::operator delete[]")]
    [InlineData("_ZNSt6vectorIiSaIiEE9push_backERKi", "std::vector<…>::push_back")]
    [InlineData("_ZNKSs4findEPKcm", "std::basic_string<…>::find")]
    [InlineData("_ZNSt8ios_base7failureB5cxx11C1EPKcRKSt10error_code", "std::ios_base::failure[abi:cxx11]::failure")]
    [InlineData("_ZN4llvm19RTDyldMemoryManagerD0Ev", "llvm::RTDyldMemoryManager::~RTDyldMemoryManager")]
    [InlineData("_ZThn16_N4llvm19RTDyldMemoryManager6anchorEv", "non-virtual thunk to llvm::RTDyldMemoryManager::anchor")]
    [InlineData("_ZN12_GLOBAL__N_16workerEPv", "(anonymous namespace)::worker")]
    [InlineData("_ZL12local_helperi", "local_helper")]
    [InlineData("_ZN7Example4WorkEv.cold", "Example::Work [clone .cold]")]
    [InlineData("_ZN4llvmlsINS_10BasicBlockEEERNS_11raw_ostreamES3_PKNS_15DomTreeNodeBaseIT_EE", "llvm::operator<<<…>")]
    [InlineData("_ZNK4llvm2cl10SubCommandcvbEv", "llvm::cl::SubCommand::operator …")]
    [InlineData("_ZZN4llvm3foo3barEvENKUlvE_clEv", "llvm::foo::bar::{lambda#1}::operator()")]
    [InlineData("_Z5BoxedIiEvT_", "Boxed<…>")]
    public void An_itanium_name_reads_as_debuggers_show_it(string symbol, string expected) =>
        Assert.Equal(expected, NativeSymbolNames.Readable(symbol));

    [Theory]
    [InlineData("?Run@Worker@App@@QEAAHH@Z", "App::Worker::Run")]
    [InlineData("??0Engine@Inner@Outer@@QEAA@XZ", "Outer::Inner::Engine::Engine")]
    [InlineData("??1Engine@Inner@Outer@@UEAA@XZ", "Outer::Inner::Engine::~Engine")]
    [InlineData("??_GEngine@Inner@Outer@@UEAAPEAXI@Z", "Outer::Inner::Engine::`scalar deleting dtor'")]
    [InlineData("??REngine@Inner@Outer@@QEAAHH@Z", "Outer::Inner::Engine::operator()")]
    [InlineData("??$Max@_J@Inner@Outer@@YA_J_J0@Z", "Outer::Inner::Max<…>")]
    [InlineData("?Get@?$Box@U?$Box@D$00@Inner@Outer@@$03@Inner@Outer@@QEBA?AU?$Box@D$00@23@H@Z", "Outer::Inner::Box<…>::Get")]
    [InlineData("?Hidden@?A0xAFF135DE@@YAHH@Z", "`anonymous namespace'::Hidden")]
    [InlineData("?Use@@YAHXZ", "Use")]
    public void A_microsoft_name_reads_as_debuggers_show_it(string symbol, string expected) =>
        Assert.Equal(expected, NativeSymbolNames.Readable(symbol));

    [Theory]
    [InlineData("memset")]
    [InlineData("__GI___wait4")]
    [InlineData("_ZGTtNKSt9exception4whatEv")] // A transaction clone.
    [InlineData("_ZN4llvm15callDefaultCtorI2XXTnNSt9enable_ifIXtlSt24is_default_constructibleIT_EEEbE4typeELb1EEEPNS_4PassEv")] // An expression.
    [InlineData("_ZTV7Example")] // A virtual table, which is no function.
    [InlineData("_Z")]
    [InlineData("_ZN3foo")]
    [InlineData("??_Xfoo@@QEAA@XZ")] // A special name this reader does not know.
    [InlineData("?Get@?$Box@$1?x@@3HA@@QEAAHXZ")] // A template argument of a kind it does not read.
    public void A_name_that_is_not_fully_understood_stays_as_recorded(string symbol) =>
        Assert.Equal(symbol, NativeSymbolNames.Readable(symbol));
}
