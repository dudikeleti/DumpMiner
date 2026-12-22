# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Validates JSON documents against a JSON Schema, whatever draft the schema declares.

With --schema, every document is validated against that file. With --versioned NAME, each document is validated
against schemas/<its schemaVersion>/NAME.schema.json, whose $id must name that same file, so a document's version is
proven to identify the schema that describes it. A document that people write, such as a heap query, has no
schemaVersion: its $schema must be the $id.
"""

import argparse
import hashlib
import json
import os
import re
import sys

from jsonschema import validators

ID_PREFIX = "https://raw.githubusercontent.com/dudikeleti/DumpMiner/master/"


def load_validator(path: str, expected_sha256: str | None):
    with open(path, "rb") as file:
        raw = file.read()
    digest = hashlib.sha256(raw).hexdigest()
    if expected_sha256 and digest != expected_sha256:
        raise ValueError(f"{path}: SHA-256 is {digest}, expected {expected_sha256}")

    schema = json.loads(raw)
    validator_class = validators.validator_for(schema)
    validator_class.check_schema(schema)
    return schema, validator_class(schema, format_checker=validator_class.FORMAT_CHECKER)


def version_of(document: object, name: str) -> str | None:
    """The version of the schema that a document says describes it; None when it names none."""
    if not isinstance(document, dict):
        return None
    if isinstance(version := document.get("schemaVersion"), str):
        return version
    named = re.fullmatch(rf"{re.escape(ID_PREFIX)}schemas/(\d+\.\d+)/{re.escape(name)}\.schema\.json", str(document.get("$schema")))
    return named and named[1]


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    target = parser.add_mutually_exclusive_group(required=True)
    target.add_argument("--schema", help="path of the JSON Schema")
    target.add_argument("--versioned", metavar="NAME", help="schema name, such as analysis-report")
    parser.add_argument("--schemas", default="schemas", help="folder of the published schemas, for --versioned")
    parser.add_argument("--schema-sha256", help="expected SHA-256 of the schema file, for a downloaded schema")
    parser.add_argument("documents", nargs="+", help="paths of the documents to validate")
    args = parser.parse_args()

    validators_by_path = {}
    invalid = 0
    for path in args.documents:
        with open(path, encoding="utf-8") as file:
            document = json.load(file)

        if args.schema:
            schema_path = args.schema
        else:
            version = version_of(document, args.versioned)
            if version is None:
                print(f"{path}: neither a schemaVersion nor a $schema that is a published {args.versioned}")
                invalid += 1
                continue
            schema_path = os.path.join(args.schemas, version, f"{args.versioned}.schema.json")
            if not os.path.isfile(schema_path):
                print(f"{path}: schemaVersion {version} has no published schema {schema_path}")
                invalid += 1
                continue

        if schema_path not in validators_by_path:
            try:
                schema, validator = load_validator(schema_path, args.schema_sha256)
            except ValueError as error:
                print(error)
                return 1
            if args.versioned:
                expected_id = f"{ID_PREFIX}schemas/{version}/{args.versioned}.schema.json"
                if schema.get("$id") != expected_id:
                    print(f"{schema_path}: $id is {schema.get('$id')}, expected {expected_id}")
                    return 1
            validators_by_path[schema_path] = validator

        errors = sorted(validators_by_path[schema_path].iter_errors(document), key=lambda e: list(e.absolute_path))
        for error in errors[:20]:
            print(f"{path}: /{'/'.join(map(str, error.absolute_path))}: {error.message}")
        print(f"{path}: {'valid' if not errors else f'{len(errors)} errors'} ({schema_path})")
        invalid += bool(errors)

    return 1 if invalid else 0


if __name__ == "__main__":
    sys.exit(main())
