// Generates TypeScript types for the documents the host returns from the published JSON Schemas, so the page reads
// the same contract as every other consumer. The output is not committed: every script that compiles the page runs
// this first.
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { compile } from 'json-schema-to-typescript';

const root = dirname(dirname(fileURLToPath(import.meta.url)));
const schemas = join(root, '..', 'schemas', '1.3');
const output = join(root, 'src', 'generated');

// The documents the page reads, and the name of each one's type.
const documents = {
    'analysis-report': 'AnalysisReport',
    'dump-info': 'DumpInfo',
    'rule-catalog': 'RuleCatalog',
    'error-report': 'ErrorReport',
    'memory-report': 'MemoryReport',
    'diff-report': 'DiffReport',
    'retained-report': 'RetainedReport',
    explanation: 'Explanation',
    investigation: 'Investigation',
    'thread-report': 'ThreadReport',
    'lock-report': 'LockReport',
    'type-report': 'TypeReport',
    'object-list-report': 'ObjectListReport',
    'object-report': 'ObjectReport',
    'root-path-report': 'RootPathReport',
    'referrer-report': 'ReferrerReport',
    'whatif-report': 'WhatIfReport',
    'module-report': 'ModuleReport',
    'method-report': 'MethodReport',
    'decompile-report': 'DecompileReport',
    'metadata-report': 'MetadataReport',
    'handle-report': 'HandleReport',
    'finalizer-queue-report': 'FinalizerQueueReport',
    'runtime-report': 'RuntimeReport',
    'whatis-report': 'WhatIsReport',
    'memory-read-report': 'MemoryReadReport',
    'segment-report': 'SegmentReport',
    'exception-list-report': 'ExceptionListReport',
    'threadpool-report': 'ThreadPoolReport',
    'timer-report': 'TimerReport',
    'async-report': 'AsyncReport',
    'object-comparison': 'ObjectComparison',
    'stack-report': 'StackReport',
    'reproduce-report': 'ReproduceReport',
    'string-report': 'StringReport',
    'sync-block-report': 'SyncBlockReport',
    'heap-verification-report': 'HeapVerificationReport',
    'out-of-memory-report': 'OutOfMemoryReport',
    'heap-query-report': 'HeapQueryReport',
    'field-list-report': 'FieldListReport',
    'query-catalog': 'QueryCatalog',
    'member-usage-report': 'MemberUsageReport',
};

await mkdir(output, { recursive: true });
for (const [file, name] of Object.entries(documents)) {
    const schema = JSON.parse(await readFile(join(schemas, `${file}.schema.json`), 'utf8'));
    // The schema's $id names the published file; types are named after the document instead.
    schema.title = name;
    const types = await compile(schema, name, {
        additionalProperties: false,
        bannerComment: `// Generated from schemas/1.3/${file}.schema.json by scripts/generate-types.mjs. Do not edit.`,
        declareExternallyReferenced: true,
        unknownAny: true,
        unreachableDefinitions: false,
    });
    await writeFile(join(output, `${file}.ts`), types);
}
