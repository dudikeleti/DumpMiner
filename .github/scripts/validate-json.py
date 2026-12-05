# Copyright (c) Dudi Keleti and DumpMiner contributors.
# SPDX-License-Identifier: Apache-2.0
"""Validates JSON documents against a JSON Schema, whatever draft the schema declares."""

import argparse
import hashlib
import json
import sys

from jsonschema import validators


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("schema", help="path of the JSON Schema")
    parser.add_argument("documents", nargs="+", help="paths of the documents to validate")
    parser.add_argument("--schema-sha256", help="expected SHA-256 of the schema file, for a downloaded schema")
    args = parser.parse_args()

    with open(args.schema, "rb") as file:
        raw = file.read()
    digest = hashlib.sha256(raw).hexdigest()
    if args.schema_sha256 and digest != args.schema_sha256:
        print(f"{args.schema}: SHA-256 is {digest}, expected {args.schema_sha256}")
        return 1

    schema = json.loads(raw)
    validator_class = validators.validator_for(schema)
    validator_class.check_schema(schema)
    validator = validator_class(schema, format_checker=validator_class.FORMAT_CHECKER)

    invalid = 0
    for path in args.documents:
        with open(path, encoding="utf-8") as file:
            document = json.load(file)
        errors = sorted(validator.iter_errors(document), key=lambda e: list(e.absolute_path))
        for error in errors[:20]:
            print(f"{path}: /{'/'.join(map(str, error.absolute_path))}: {error.message}")
        print(f"{path}: {'valid' if not errors else f'{len(errors)} errors'}")
        invalid += bool(errors)

    return 1 if invalid else 0


if __name__ == "__main__":
    sys.exit(main())
