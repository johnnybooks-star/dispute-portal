#!/usr/bin/env python3
"""Fails when a CodeQL SARIF file holds a security finding of high or critical severity.

Code scanning keeps every finding, but its results only block a merge if the repository's rules say so. This makes the
job itself fail, so the rule travels with the code. A finding is high when its rule's security-severity is 7.0 or more
(GitHub's scale). Findings dismissed in the code with a suppression are not counted.

Usage: high-severity.py <sarif file or directory of them>
"""

import json
import pathlib
import sys

HIGH = 7.0


def severities(run):
    """Each rule's security-severity, from the tool and from any query packs it ran."""
    found = {}
    components = [run["tool"]["driver"], *run["tool"].get("extensions", [])]
    for component in components:
        for rule in component.get("rules", []):
            value = rule.get("properties", {}).get("security-severity")
            if value is not None:
                found[rule["id"]] = float(value)
    return found


def high_findings(sarif):
    for run in sarif.get("runs", []):
        rules = severities(run)
        for result in run.get("results", []):
            if result.get("suppressions"):
                continue
            rule = result.get("ruleId") or result.get("rule", {}).get("id")
            severity = rules.get(rule, 0.0)
            if severity >= HIGH:
                location = result.get("locations", [{}])[0].get("physicalLocation", {})
                path = location.get("artifactLocation", {}).get("uri", "?")
                line = location.get("region", {}).get("startLine", "?")
                yield f"{rule} ({severity}) at {path}:{line}: {result['message']['text']}"


def main(target):
    target = pathlib.Path(target)
    files = sorted(target.glob("*.sarif")) if target.is_dir() else [target]
    if not files:
        print(f"No SARIF files in {target}", file=sys.stderr)
        return 2
    findings = [f for path in files for f in high_findings(json.loads(path.read_text()))]
    for finding in findings:
        print(finding, file=sys.stderr)
    print(f"{len(findings)} high or critical finding(s) in {len(files)} file(s)")
    return 1 if findings else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
