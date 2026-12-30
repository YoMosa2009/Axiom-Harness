"""Ends with 1 unless the test run in this file came to its end without a failure:  check_tests.py core-tests.txt"""
import re, sys
from pathlib import Path


def problem(text):
    totals = re.findall(r"Total: (\d+), Errors: (\d+), Failed: (\d+)", text)
    if not totals:
        return "the tests did not come to their end"
    total, errors, failed = map(int, totals[-1])
    if errors or failed or "[FAIL]" in text:
        return f"{failed} failed, {errors} errors"
    return None if total else "no test ran"


if __name__ == "__main__":
    file = Path(sys.argv[1])
    found = problem(file.read_text(encoding="utf-8", errors="replace")) if file.is_file() else "no test results"
    print(found or "all tests passed")
    sys.exit(1 if found else 0)
