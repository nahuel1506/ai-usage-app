"""Validate offline test evidence. Only an explicit performance check repeats its command."""
from __future__ import annotations

import re
from statistics import median

from .evaluators import parse_test_output


def _consistent(percent, covered, total):
    if total <= 0 or not 0 <= covered <= total:
        return False
    # Reporters either round to the nearest digit or truncate (e.g. Istanbul's 66.66 for 2/3).
    unit = 10.0 ** -len(percent.partition(".")[2])
    difference = 100 * covered / total - float(percent)
    return -unit / 2 - 1e-9 <= difference < unit


def _line_coverage(output):
    # Istanbul text-summary, Node / Istanbul tables, and coverage.py without branch coverage.
    # Only a global line column is comparable. A pass ratio or a per-file percentage is not coverage.
    found = []
    line_column = None
    python_lines = False
    for raw in output.splitlines():
        line = raw.lstrip("#ℹ ").strip().lower()
        value = re.fullmatch(r"lines\s*:\s*(\d{1,3}(?:\.\d+)?)\s*%"
                             r"(?:\s*\(\s*(\d{1,10})\s*/\s*(\d{1,10})\s*\))?", line)
        if value:
            if value[3] and not _consistent(value[1], int(value[2]), int(value[3])):
                return None
            found.append(float(value[1]))
        elif "|" in line:
            fields = [cell.strip() for cell in line.split("|")]
            if fields[0] == "file":
                line_column = next((i for i, name in enumerate(fields) if name in ("% lines", "line %")), None)
            elif fields[0] == "all files" and line_column is not None and line_column < len(fields):
                text = fields[line_column].removesuffix("%").strip()
                if re.fullmatch(r"\d{1,3}(?:\.\d+)?", text):
                    found.append(float(text))
        elif line.startswith("name "):
            python_lines = line.split()[:4] == ["name", "stmts", "miss", "cover"]
        elif python_lines and (total := re.fullmatch(r"total\s+(\d{1,10})\s+(\d{1,10})\s+(\d{1,3}(?:\.\d+)?)%", line)):
            statements, missed = int(total[1]), int(total[2])
            if not _consistent(total[3], statements - missed, statements):
                return None
            found.append(float(total[3]))
    return found[0] if len(found) == 1 and found[0] <= 100 else None


def _cases(output, count, total, passed, failed):
    # Compare only complete lists with unique IDs, never infer changed cases from equal totals.
    if not total:
        return {}
    if re.search(r"(?m)^Ran\s+\d+\s+tests?\s+in\b", output):
        # unittest -v needs the class/module as well as the method.
        rows = re.findall(r"(?m)^(\S+ \([^)]+\)) \.\.\. (ok|FAIL|ERROR)\s*$", output)
        cases = {name: state == "ok" for name, state in rows}
        if len(rows) != total:
            return {}
    else:
        if len(passed) + len(failed) != total or any(
                re.search(r"(?i)\s#\s*(?:skip|todo)\b", name) for name in passed + failed):
            return {}
        cases = {name: True for name in passed}
        cases.update((name, False) for name in failed)
    return cases if len(cases) == total and sum(cases.values()) == count else {}


def _summary(clean, code):
    """Require a single complete test summary, not a log line mentioning passed tasks."""
    clean = re.sub(r"(?m)^ℹ\s+", "# ", clean)
    tap = re.findall(r"(?m)^#\s+(tests|pass|fail|skipped|todo|cancelled)\s+(\d+)\s*$", clean)
    ran = re.findall(r"(?m)^Ran\s+\d+\s+tests?\s+in\b", clean)
    pytest = re.findall(r"(?m)^=*[ \t]*((?:\d+ [a-z]+, )*\d+ [a-z]+) in [\d.]+s(?: \([\d:]+\))?[ \t=]*\r?$", clean)
    reports = bool(tap) + len(ran) + len(pytest)
    if not reports:
        return None
    if reports != 1 or "… salida recortada" in clean:
        raise ValueError()
    _, count, total, ok, failed = parse_test_output(clean, code, name_limit=None)
    omitted = 0
    if tap:
        values = {key: int(value) for key, value in tap}
        if len(values) != len(tap) or total is None:
            raise ValueError()
        omitted = sum(values.get(key, 0) for key in ("skipped", "todo", "cancelled"))
        if "fail" in values and count + values["fail"] + omitted != total:
            raise ValueError()
        if len(failed) > total - count or len(ok) + len(failed) > total:
            raise ValueError()
        if count == total and any(re.search(r"(?i)\s#\s*(?:skip|todo)\b", name) for name in ok):
            raise ValueError()
    elif ran:
        summaries = re.findall(r"(?m)^(OK|FAILED)(?: \(([^)]*)\))?[ \t]*\r?$", clean)
        if len(summaries) != 1 or total is None:
            raise ValueError()
        state, detail = summaries[0]
        if detail and not re.fullmatch(r"[a-z ]+=\d+(?:, [a-z ]+=\d+)*", detail):
            raise ValueError()
        fields = re.findall(r"([a-z ]+)=(\d+)", detail)
        counters = {key.strip(): int(value) for key, value in fields}
        if len(counters) != len(fields) or set(counters) - {"failures", "errors", "skipped", "expected failures", "unexpected successes"}:
            raise ValueError()
        if (state == "FAILED") != (count < total) or counters.get("unexpected successes"):
            raise ValueError()
        omitted = counters.get("skipped", 0) + counters.get("expected failures", 0)
        count -= omitted
        if count == total and re.search(r"(?m) \.\.\. (?:FAIL|ERROR|skipped|expected failure)\b", clean):
            raise ValueError()
    else:
        if code not in (0, 1) or re.search(r"(?im)\bERROR collecting\b", clean):
            raise RuntimeError("El ejecutor se interrumpió o no pudo cargar las pruebas.")
        fields = [part.split() for part in pytest[0].split(", ")]
        counters = {key: int(value) for value, key in fields}
        if len(counters) != len(fields) or set(counters) - {
            "passed", "failed", "error", "errors", "skipped", "warning", "warnings",
            "xfailed", "xpassed", "deselected"
        }:
            raise ValueError()
        omitted = sum(counters.get(key, 0) for key in ("skipped", "xfailed", "xpassed"))
        count = counters.get("passed", 0)
        total = count + omitted + sum(counters.get(key, 0) for key in ("failed", "error", "errors"))
        if count == total and re.search(r"(?m)^(?:FAILED |ERROR |[^\s]+::[^\s]+ (?:FAILED|ERROR|SKIPPED)\b)", clean):
            raise ValueError()
    if not 0 <= count <= count + omitted <= total <= 2_147_483_647:
        raise ValueError()
    return count, total, omitted, _cases(clean, count, total, ok, failed)


def check_result(label, code, log, ms, baseline=None):
    result = dict(name=label, log=log[:16000], durationMs=ms, completed=None, total=None)

    def finish(status, reason=""):
        return dict(result, passed=status == "passed", status=status, reason=reason)

    if label == "Rendimiento":
        return finish("passed") if code == 0 else finish("error", "No se completó la medición.")
    clean = re.sub(r"\x1b\[[0-9;]*m", "", log)
    result["lineCoverage"] = _line_coverage(clean)
    if code < 0 or code in (126, 127, 137):
        return finish("error", "No se pudo completar el comando de pruebas.")
    try:
        summary = _summary(clean, code)
    except RuntimeError as error:
        return finish("error", str(error))
    except ValueError:
        return finish("unverified", "El conteo de pruebas es incompleto o contradictorio.")
    if summary is None:
        if code:
            return finish("error", "El comando falló sin informar resultados de pruebas.")
        return finish("unverified", "El comando terminó sin un conteo de pruebas reconocible.")
    count, total, omitted, cases = summary
    result.update(completed=count, total=total)
    if omitted:
        result["skipped"] = omitted
    reference = baseline if isinstance(baseline, dict) else {"total": baseline}
    minimum = reference.get("total")
    if baseline is None and cases:
        result["cases"] = cases
    elif (cases or total == 0) and (previous := reference.get("cases")):
        common = previous.keys() & cases.keys()
        if missing := len(previous) - len(common):
            result["missing"] = missing
        if common:
            result.update(compared=len(common),
                          regressions=sum(previous[k] and not cases[k] for k in common),
                          fixes=sum(not previous[k] and cases[k] for k in common))
    if result.get("missing") or (minimum and total < minimum):
        return finish("unverified", "Faltan pruebas de la versión original.")
    if total == 0:
        return finish("unverified", "No se encontraron pruebas.")
    if count + omitted < total:
        return finish("failed")
    if code:
        return finish("error", "El comando terminó con un error después de las pruebas.")
    if omitted:
        return finish("unverified", "Hay pruebas sin ejecutar o sin un resultado definitivo.")
    if reference.get("cases") and not cases:
        return finish("unverified", "Faltan identificadores para confirmar las pruebas originales.")
    return finish("passed")


def performance_result(run):
    """Run one warm-up and five samples in the same disposable environment."""
    samples = []
    for index in range(6):
        try:
            code, log, ms = run()
        except TimeoutError as error:
            code, log, ms = -1, str(error), 0
        if code:
            result = check_result("Rendimiento", code, log, ms)
            result["reason"] = "Falló el calentamiento." if not index else f"Falló la medición {index} de 5."
            return result
        if index:
            samples.append(ms)
    return dict(check_result("Rendimiento", 0, log, median(samples)), samplesMs=samples)
