"""Turn one machine's measurements, sizes and web view facts into a Markdown table."""

import json
import sys


def mib(value: float | None) -> str:
    return "n/a" if value is None else f"{value / 2**20:.1f} MiB"


def ms(value: float | None) -> str:
    return "n/a" if value is None else f"{value:.0f} ms"


def main() -> int:
    measurements_path, sizes_path, webview_path = sys.argv[1:4]
    with open(measurements_path, encoding="utf-8") as file:
        measurements = json.load(file)
    with open(sizes_path, encoding="utf-8") as file:
        sizes = json.load(file)
    with open(webview_path, encoding="utf-8") as file:
        webview = json.load(file)

    lines = [
        f"### {measurements['platform']} ({measurements['machine']}, {measurements['cpus']} CPUs)",
        "",
        f"Web view: {webview['webView']} {webview.get('version') or 'version unknown'}. "
        f"Engine input: {measurements['dump'] or 'none (rules --json)'}.",
        "",
        "| Shell | Runs | Page painted | Engine result rendered | Engine run | 1 MiB to page | 10 MiB to page | Idle USS | Idle RSS |",
        "|---|---|---|---|---|---|---|---|---|",
    ]
    for name, shell in measurements["shells"].items():
        m = shell["summary"]["median"]
        lines.append(f"| {name} | {shell['summary']['runs']} | {ms(m['readyMs'])} | {ms(m['renderedMs'])} | {ms(m['engineMs'])} | "
                     f"{ms(m['ipc1MiBMs'])} | {ms(m['ipc10MiBMs'])} | {mib(m['idleUssBytes'])} | {mib(m['idleRssBytes'])} |")
    lines += ["", "Medians; times from process start. Idle memory is the shell plus its web view processes.", "",
              "| Artifact | Size | Files | Zipped |", "|---|---|---|---|"]
    for label, size in sizes.items():
        lines.append(f"| {label} (`{size['path']}`) | {mib(size['bytes'])} | {size['files']} | {mib(size['zippedBytes'])} |")
    print("\n".join(lines))
    return 0


if __name__ == "__main__":
    sys.exit(main())
