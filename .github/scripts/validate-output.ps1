# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0

# Validates the documents that tests and the command-line tool wrote to an output folder, one subfolder per kind:
# each JSON document against schemas/<its schemaVersion>/<kind's schema>.schema.json, with an independent validator,
# and each SARIF log against the SARIF schema.
param(
    [Parameter(Mandatory)] [string] $Output,
    # The kinds the job wrote, so that a step that wrote nothing fails here instead of passing unchecked.
    [Parameter(Mandatory)] [string[]] $Expected,
    # Also validate the documents kept from every version, which later versions must still read.
    [switch] $Golden
)

$ErrorActionPreference = 'Stop'

# The schema of each kind. Under mcp, each subfolder is named after the schema of the tool results in it.
$schemas = @{
    analysis = 'analysis-report'
    compare = 'object-comparison'
    diff = 'diff-report'
    error = 'error-report'
    evaluation = 'evaluation-report'
    exceptions = 'exception-list-report'
    explanation = 'explanation'
    finalizer = 'finalizer-queue-report'
    handles = 'handle-report'
    info = 'dump-info'
    investigation = 'investigation'
    memory = 'memory-report'
    modules = 'module-report'
    object = 'object-report'
    objects = 'object-list-report'
    retained = 'retained-report'
    roots = 'root-path-report'
    rules = 'rule-catalog'
    segments = 'segment-report'
    stack = 'stack-report'
    threads = 'thread-report'
    types = 'type-report'
    whatif = 'whatif-report'
}
$sarifSchemaUrl = 'https://docs.oasis-open.org/sarif/sarif/v2.1.0/errata01/os/schemas/sarif-schema-2.1.0.json'
$sarifSchemaSha256 = 'c3b4bb2d6093897483348925aaa73af03b3e3f4bd4ca38cef26dcb4212a2682e'

$repository = (Resolve-Path (Join-Path $PSScriptRoot ../..)).Path
$temp = $env:RUNNER_TEMP ?? [IO.Path]::GetTempPath()

foreach ($kind in $Expected) {
    if (-not (Test-Path (Join-Path $Output $kind) -PathType Container)) { throw "No $kind output was written to $Output." }
}

# A virtual environment, because the runners' system Python refuses package installs.
$venv = Join-Path $temp validate-venv
& ($IsWindows ? 'python' : 'python3') -m venv $venv
if ($LASTEXITCODE -ne 0) { throw 'Creating the virtual environment failed.' }
$python = $IsWindows ? (Join-Path $venv Scripts/python.exe) : (Join-Path $venv bin/python)
& $python -m pip install --disable-pip-version-check --quiet --require-hashes --only-binary :all: -r (Join-Path $PSScriptRoot requirements.txt)
if ($LASTEXITCODE -ne 0) { throw 'pip install failed.' }

function Get-Documents([string] $folder, [string] $filter) {
    @(Get-ChildItem $folder -Filter $filter -File | ForEach-Object FullName)
}

# $target is --versioned <schema name>, or --schema <file> with its expected SHA-256.
function Test-Documents([string[]] $target, [string] $what, [string[]] $documents) {
    if ($documents.Count -eq 0) { throw "There is no $what document to validate." }
    # A hundred at a time: a Windows command line holds at most 32,767 characters.
    for ($first = 0; $first -lt $documents.Count; $first += 100) {
        [string[]] $batch = $documents[$first..([Math]::Min($first + 99, $documents.Count - 1))]
        & $python (Join-Path $PSScriptRoot validate-json.py) --schemas (Join-Path $repository schemas) @target @batch
        if ($LASTEXITCODE -ne 0) { throw "Validation against the $what schema failed." }
    }
}

foreach ($folder in Get-ChildItem $Output -Directory) {
    if ($folder.Name -eq 'mcp') {
        $tools = @(Get-ChildItem $folder -Directory)
        if ($tools.Count -eq 0) { throw 'No MCP tool result was saved.' }
        foreach ($tool in $tools) { Test-Documents @('--versioned', $tool.Name) $tool.Name (Get-Documents $tool.FullName *.json) }
        continue
    }

    $schema = $schemas[$folder.Name]
    if (-not $schema) { throw "There is no schema for the output in $($folder.Name): add it to $PSCommandPath." }
    Test-Documents @('--versioned', $schema) $schema (Get-Documents $folder.FullName *.json)

    if ($folder.Name -eq 'analysis') {
        $sarifSchema = Join-Path $temp sarif-schema-2.1.0.json
        Invoke-WebRequest $sarifSchemaUrl -OutFile $sarifSchema
        Test-Documents @('--schema', $sarifSchema, '--schema-sha256', $sarifSchemaSha256) SARIF (Get-Documents $folder.FullName *.sarif)
    }
}

if ($Golden) {
    Get-ChildItem (Join-Path $repository tests/golden) -Recurse -Filter *.json |
        Group-Object BaseName |
        ForEach-Object { Test-Documents @('--versioned', $_.Name) $_.Name $_.Group.FullName }
}
