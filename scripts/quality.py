"""CI와 로컬에서 동일한 계약, 커버리지, 의존성 및 비밀정보 검사를 실행한다."""

import argparse
import hashlib
import json
import pathlib
import re
import subprocess
import sys
import urllib.request
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parents[1]


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT).decode("utf-8")


def contract(args):
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    url = f"http://127.0.0.1:{args.port}/swagger/v1/swagger.json"
    with opener.open(url, timeout=10) as response:
        spec = json.load(response)
    flow = spec["components"]["securitySchemes"]["oidc"]["flows"]["authorizationCode"]
    for field in ("authorizationUrl", "tokenUrl"):
        flow[field] = re.sub(r"^http://localhost:\d+/", "http://localhost:{port}/", flow[field])
    sections = {key: value for key, value in spec.items() if key not in ("paths", "components")}
    for group in ("paths", "components"):
        for key, value in spec[group].items():
            if key == "schemas":
                sections.update({"schema " + name: schema for name, schema in value.items()})
            else:
                sections[group + " " + key] = value
    hashes = {}
    for name, section in sections.items():
        canonical = json.dumps(section, ensure_ascii=False, sort_keys=True, separators=(",", ":"))
        hashes[name] = hashlib.sha256(canonical.encode()).hexdigest()
    target = ROOT / "infra/openapi.sha256.json"
    if args.update:
        if not spec["paths"] or not spec["components"]["schemas"]:
            sys.exit("Empty specification")
        target.write_text(json.dumps(hashes, sort_keys=True, indent=2) + "\n", encoding="utf-8", newline="\n")
    baseline = json.loads(target.read_text(encoding="utf-8"))
    changes = sorted(k for k in baseline.keys() | hashes.keys() if baseline.get(k) != hashes.get(k))
    if changes:
        sys.exit("OpenAPI changed: " + ", ".join(changes))
    print(f"OpenAPI: {len(spec['paths'])} paths, {len(hashes)} contract sections")


def changed_lines(base):
    if not base or not base.strip("0"):
        return None
    if not re.fullmatch(r"HEAD|[0-9a-fA-F]{7,40}", base):
        sys.exit("Invalid base revision")
    lines = set()
    file = None
    for row in git("diff", "--no-color", "-U0", base, "--", "src/TaskApi").splitlines():
        if row.startswith("+++ b/src/TaskApi/"):
            file = row[len("+++ b/src/TaskApi/"):]
        match = re.match(r"@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@", row)
        if match and file:
            start, length = int(match[1]), int(match[2] or 1)
            lines.update((file, no) for no in range(start, start + length))
    for file in git("ls-files", "--others", "--exclude-standard", "--", "src/TaskApi").splitlines():
        if file.endswith(".cs"):
            lines.update((file[len("src/TaskApi/"):], i + 1)
                         for i, _ in enumerate((ROOT / file).read_bytes().splitlines()))
    return lines


def coverage(args):
    reports = list(args.results.rglob("coverage.cobertura.xml"))
    if not reports:
        sys.exit("Missing coverage report")
    report = ET.parse(max(reports, key=lambda p: p.stat().st_mtime_ns)).getroot()
    changed = changed_lines(args.base)
    hits = {}
    for cls in report.findall(".//class"):
        file = cls.attrib["filename"].replace("\\", "/").split("src/TaskApi/")[-1]
        for row in cls.findall("./lines/line"):
            key = (file, int(row.attrib["number"]))
            hits[key] = hits.get(key, False) or int(row.attrib["hits"]) > 0
    core = {k for k in hits if k[0].startswith(("Features/", "Infrastructure/"))}
    new = hits.keys() if changed is None else hits.keys() & changed
    if not core:
        sys.exit("No feature or infrastructure code in coverage report")
    checks = {
        "lines": (float(report.attrib["line-rate"]), .90),
        "branches": (float(report.attrib["branch-rate"]), .73),
        "core": (sum(hits[k] for k in core) / len(core), .90),
    }
    if new:
        checks["changed"] = (sum(hits[k] for k in new) / len(new), .85)
    print(f"Executable lines: core={len(core)}, changed={len(new)}")
    for label, (value, minimum) in checks.items():
        print(f"{label} {value:.2%} / minimum {minimum:.0%}")
    if any(value < minimum for value, minimum in checks.values()):
        sys.exit("Coverage below baseline")


def secrets(_):
    forbidden = re.compile(
        rb"-----BEGIN (?:RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----|"
        rb"\b(?:gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[\w]{60,}|AKIA[A-Z0-9]{16}|"
        rb"eyJ[\w-]{12,}\.eyJ[\w-]{12,}\.[\w-]{20,})\b|"
        rb"(?i:\b(?:password|client_secret|api_key)\s*=\s*['\"]?[A-Za-z0-9+/=_-]{20,})"
    )
    files = git("ls-files", "--cached", "--others", "--exclude-standard", "-z").split("\0")
    issues = []
    for name in filter(None, files):
        path = ROOT / name
        if not path.is_file() or path.is_symlink():
            continue
        if name.endswith(("secrets.json", ".pfx", ".key")) or name.split("/")[-1] == ".env":
            issues.append(name)
        elif forbidden.search(path.read_bytes()):
            issues.append(name)
    if issues:
        sys.exit("Potential secret in " + ", ".join(issues))
    print("Secret pattern check passed")


def audit(args):
    report = json.loads(args.report.read_text(encoding="utf-8-sig"))
    if not report.get("projects") or any(log.get("level") == "error" or log.get("code") in ("NU1900", "NU1905")
                                         for log in report.get("logs", [])):
        sys.exit("Incomplete package vulnerability report")
    vulnerable = set()
    for project in report["projects"]:
        for tfm in project.get("frameworks", []):
            for group in ("topLevelPackages", "transitivePackages"):
                for package in tfm.get(group, []):
                    if package.get("vulnerabilities"):
                        vulnerable.add(package["id"])
    if vulnerable:
        sys.exit("Vulnerable packages: " + ", ".join(sorted(vulnerable)))
    print("No known package vulnerabilities reported")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    commands = parser.add_subparsers(required=True)
    api = commands.add_parser("contract")
    api.add_argument("--port", type=int, default=18083)
    api.add_argument("--update", action="store_true")
    api.set_defaults(run=contract)
    cov = commands.add_parser("coverage")
    cov.add_argument("--base", default="HEAD")
    cov.add_argument("--results", type=pathlib.Path, default=ROOT / "artifacts/results")
    cov.set_defaults(run=coverage)
    commands.add_parser("secrets").set_defaults(run=secrets)
    packages = commands.add_parser("audit")
    packages.add_argument("report", type=pathlib.Path)
    packages.set_defaults(run=audit)
    options = parser.parse_args()
    options.run(options)
