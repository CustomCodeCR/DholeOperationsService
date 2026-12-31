#!/usr/bin/env python3
"""Run the document recovery with standard libpq connection settings (dry-run by default)."""
import argparse
import json
from pathlib import Path
import re
import subprocess

root = Path(__file__).resolve().parent.parent
source = root / "src/Dhole.Operations.Domain/Services/OperationsDocumentCatalog.cs"
pattern = re.compile(r'^\s*new\("([A-Z0-9_]+)", "([^"]+)", "([^"]+)", (true|false), (true|false), "([^"]+)", (true|false)\),$')


def catalog():
    entries = []
    for line in source.read_text().splitlines():
        if not line.strip().startswith('new("'):
            continue
        code, label, category, versioned, generated, classification, legacy = pattern.fullmatch(line).groups()
        entries.append(dict(code=code, label=label, category=category, versioned=versioned == "true",
                            generated=generated == "true", classification=classification, legacy=legacy == "true"))
    assert entries and len({entry["code"] for entry in entries}) == len(entries)
    return entries


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--apply", action="store_true", help="Apply the audited recovery with writes paused")
    parser.add_argument("--catalog", action="store_true", help="Print the classification matrix and exit")
    args = parser.parse_args()
    entries = catalog()
    if args.catalog:
        print("Código\tDocumento\tTipo\tLegado")
        for entry in entries:
            print(entry["code"], entry["label"], "VERSIONED" if entry["versioned"] else "UNLIMITED",
                  "Sí" if entry["legacy"] else "No", sep="\t")
    else:
        subprocess.run(["psql", "-X", "-v", f"apply={str(args.apply).lower()}", "-v",
                        "catalog=" + json.dumps(entries), "-f",
                        str(root / "scripts/recover_document_families.sql")], check=True)
