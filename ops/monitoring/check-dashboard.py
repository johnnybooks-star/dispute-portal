#!/usr/bin/env python3
"""Checks every query in the Grafana dashboard with promtool, so a typo fails CI instead of showing an empty panel.

Grafana's own variables are replaced with fixed windows first, then each query is written as a recording rule and
checked with `promtool check rules`. JSON is valid YAML, so no YAML library is needed.

Usage: check-dashboard.py <dashboard.json> <path to promtool>
"""

import json
import subprocess
import sys
import tempfile

GRAFANA_VARIABLES = {"$__range": "1h", "$__rate_interval": "5m", "$__interval": "1m"}


def queries(dashboard):
    for panel in dashboard["panels"]:
        for target in panel.get("targets", []):
            yield panel["title"], target["expr"]


def main(dashboard_path, promtool):
    with open(dashboard_path, encoding="utf-8") as handle:
        dashboard = json.load(handle)

    rules = []
    for index, (title, expr) in enumerate(queries(dashboard)):
        for variable, value in GRAFANA_VARIABLES.items():
            expr = expr.replace(variable, value)
        rules.append({"record": f"dashboard:query_{index}", "expr": expr, "labels": {"panel": title}})

    if not rules:
        print("The dashboard has no queries.", file=sys.stderr)
        return 1

    with tempfile.NamedTemporaryFile("w", suffix=".yaml", delete=False, encoding="utf-8") as handle:
        json.dump({"groups": [{"name": "dashboard-queries", "rules": rules}]}, handle)

    result = subprocess.run([promtool, "check", "rules", handle.name], check=False)
    print(f"Checked {len(rules)} dashboard queries.")
    return result.returncode


if __name__ == "__main__":
    if len(sys.argv) != 3:
        print(__doc__, file=sys.stderr)
        sys.exit(2)
    sys.exit(main(sys.argv[1], sys.argv[2]))
