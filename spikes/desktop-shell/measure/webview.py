"""Record which system web view this machine has: the engine both shells render with."""

import json
import platform
import subprocess
import sys


def run(command: list[str]) -> str | None:
    try:
        return subprocess.run(command, capture_output=True, text=True, check=True).stdout.strip()
    except (OSError, subprocess.CalledProcessError):
        return None


def windows() -> dict:
    import winreg

    # Where the Evergreen WebView2 Runtime records its version, machine-wide and per user:
    # https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution
    client = r"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
    for hive, key in [(winreg.HKEY_LOCAL_MACHINE, rf"SOFTWARE\WOW6432Node\{client}"),
                      (winreg.HKEY_LOCAL_MACHINE, rf"SOFTWARE\{client}"),
                      (winreg.HKEY_CURRENT_USER, rf"Software\{client}")]:
        try:
            with winreg.OpenKey(hive, key) as handle:
                version, _ = winreg.QueryValueEx(handle, "pv")
                if version and version != "0.0.0.0":
                    return {"webView": "WebView2 Evergreen Runtime", "version": version}
        except OSError:
            continue
    return {"webView": "WebView2 Evergreen Runtime", "version": None}


def linux() -> dict:
    version = run(["dpkg-query", "-W", "-f=${Version}", "libwebkit2gtk-4.1-0"])
    return {"webView": "WebKitGTK 4.1 (libwebkit2gtk-4.1-0)", "version": version}


def macos() -> dict:
    safari = run(["defaults", "read", "/Applications/Safari.app/Contents/Info.plist", "CFBundleShortVersionString"])
    return {"webView": "WKWebView (system WebKit)", "version": safari and f"Safari {safari}",
            "macOS": run(["sw_vers", "-productVersion"])}


def main() -> int:
    system = platform.system()
    info = windows() if system == "Windows" else macos() if system == "Darwin" else linux()
    info["os"] = system
    info["platform"] = platform.platform()
    with open(sys.argv[1], "w", encoding="utf-8") as file:
        json.dump(info, file, indent=2)
    print(json.dumps(info))
    return 0


if __name__ == "__main__":
    sys.exit(main())
