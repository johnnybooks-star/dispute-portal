#!/usr/bin/env python3
"""Recomputes the audit chain test vectors using only Python's standard library.

The .NET implementation (AuditHash.CanonicalJson and AuditHash.Compute) and this script must agree on every vector.
That proves the canonical form does not depend on .NET, so an auditor can check an exported audit chain with their
own tools: sort the keys, write no whitespace, keep non-ASCII characters as they are, encode as UTF-8, and hash the
previous record's hash followed by those bytes with SHA-256.

Usage: python3 verify-audit-vectors.py [path/to/audit-chain-vectors.json]
Exit code 0 when every vector matches, 1 otherwise.
"""

import hashlib
import json
import pathlib
import sys

# The properties that make up a record's canonical form. Everything else in a vector is an expected result.
FIELDS = ("action", "actorId", "actorType", "data", "entityId", "entityType", "occurredAt", "position", "traceId")


def canonical(record: dict) -> bytes:
    content = {name: record[name] for name in FIELDS}
    return json.dumps(content, sort_keys=True, ensure_ascii=False, separators=(",", ":")).encode("utf-8")


def chain_hash(previous_hex, record: dict) -> str:
    previous = bytes.fromhex(previous_hex) if previous_hex else b""
    return hashlib.sha256(previous + canonical(record)).hexdigest()


def main() -> int:
    default = pathlib.Path(__file__).with_name("audit-chain-vectors.json")
    path = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else default
    records = json.loads(path.read_text(encoding="utf-8"))["records"]

    problems = []
    previous = None
    for expected_position, record in enumerate(records, start=1):
        position = record["position"]
        # Positions count from 1 without gaps, so a removed or reordered record shows even when its neighbours'
        # hashes were recomputed to match.
        if position != expected_position:
            problems.append(f"position {position}: expected position {expected_position}")
        if record["prevHash"] != previous:
            problems.append(f"position {position}: previous hash does not link to the record before it")
        if canonical(record).decode("utf-8") != record["canonical"]:
            problems.append(f"position {position}: canonical JSON differs")
        if chain_hash(previous, record) != record["hash"]:
            problems.append(f"position {position}: hash differs")
        previous = record["hash"]

    for problem in problems:
        print(problem, file=sys.stderr)
    print(f"{len(records)} audit vectors checked, {len(problems)} problem(s).")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
