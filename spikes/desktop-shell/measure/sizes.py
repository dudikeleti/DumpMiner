"""Record the size of each shell's files and installers.

Each argument is label=pattern, where the pattern is a path or a glob that matches one path.
A folder's size is the sum of its files; a file's size is its length. Every entry also gets the size of a deflate-compressed zip of its content, a
format-neutral measure of what a download of it costs.
"""

import glob
import io
import json
import os
import sys
import zipfile


def files(path: str) -> list[str]:
    if os.path.isfile(path):
        return [path]
    return [os.path.join(root, name) for root, _, names in os.walk(path) for name in names]


def measure(path: str) -> dict:
    paths = files(path)
    total = sum(os.path.getsize(p) for p in paths)
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for p in paths:
            archive.write(p, os.path.relpath(p, os.path.dirname(path) if os.path.isfile(path) else path))
    return {"bytes": total, "files": len(paths), "zippedBytes": buffer.getbuffer().nbytes}


def main() -> int:
    output, entries = sys.argv[1], sys.argv[2:]
    result = {}
    for entry in entries:
        label, pattern = entry.split("=", 1)
        matches = glob.glob(pattern, recursive=True)
        if len(matches) != 1:
            raise FileNotFoundError(f"{label}: {pattern} matches {len(matches)} paths: {matches}")
        path = matches[0]
        result[label] = {"path": os.path.basename(path.rstrip("/\\")), **measure(path)}
        size = result[label]
        print(f"{label}: {size['bytes'] / 2**20:.1f} MiB in {size['files']} files, zipped {size['zippedBytes'] / 2**20:.1f} MiB")
    with open(output, "w", encoding="utf-8") as file:
        json.dump(result, file, indent=2)
    return 0


if __name__ == "__main__":
    sys.exit(main())
