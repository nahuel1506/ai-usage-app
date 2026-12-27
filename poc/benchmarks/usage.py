"""Provider accounting shared by native drivers, isolated tasks, and the laboratory."""


def normalize_usage_summary(
    *,
    calls: int = 0,
    input_tokens: int = 0,
    cached_input_tokens: int = 0,
    cache_write_input_tokens: int = 0,
    output_tokens: int = 0,
    reasoning_output_tokens: int = 0,
    total_tokens: int = 0,
    inclusive_input: bool = True,
    cli_version: str | None = None,
    mode: str = "agentic",
    skills_loaded: list[str] | None = None,
    skills_activated: list[str] | None = None,
) -> dict:
    """Compute a consistent, provider-aware telemetry summary including cache hit rate."""
    input_pool = input_tokens if inclusive_input else (input_tokens + cached_input_tokens + cache_write_input_tokens)
    cache_hit = round((cached_input_tokens / input_pool) * 100.0, 2) if input_pool > 0 else 0.0
    computed_total = max(total_tokens, input_pool + output_tokens)
    return {
        "calls": max(0, int(calls)),
        "input_tokens": max(0, int(input_tokens)),
        "cached_input_tokens": max(0, int(cached_input_tokens)),
        "cache_write_input_tokens": max(0, int(cache_write_input_tokens)),
        "output_tokens": max(0, int(output_tokens)),
        "reasoning_output_tokens": max(0, int(reasoning_output_tokens)),
        "total_tokens": max(0, int(computed_total)),
        "cache_hit_rate_pct": max(0.0, min(100.0, cache_hit)),
        "cli_version": cli_version,
        "mode": mode,
        "skills_loaded": list(skills_loaded or []),
        "skills_activated": list(skills_activated or []),
    }


def billing_tokens(usage: dict, *, inclusive: bool) -> dict[str, int] | None:
    """Keep only billable counters. Codex includes cached tokens in its input."""
    counts = dict(input=usage.get("input_tokens"), cacheRead=usage.get("cached_input_tokens"),
                  cacheWrite=usage.get("cache_write_input_tokens", 0), output=usage.get("output_tokens"))
    if any(type(value) is not int or value < 0 for value in counts.values()):
        return None
    cache = counts["cacheRead"] + counts["cacheWrite"]
    if inclusive and cache > counts["input"]:
        return None
    total = counts["input"] + counts["output"] + (0 if inclusive else cache)
    return counts if total > 0 and total == usage.get("total_tokens") else None


def accumulate_codex_usage_event(ev: dict, totals: dict, seen_responses: set[str], source_key: str = "") -> dict | None:
    """Count one record or completed turn, skipping response IDs already seen in this run."""
    kind = ev.get("type")
    if kind == "token_usage_record":
        payload = ev.get("payload") or {}
        usage = payload.get("usage")
        if not isinstance(usage, dict):
            return None
        key = str(payload.get("response_id") or "")
    elif kind == "turn.completed" and isinstance(ev.get("usage"), dict):
        usage = ev["usage"]
        key = f"turn:{source_key}:{totals['calls']}:{usage.get('input_tokens')}:{usage.get('output_tokens')}"
    else:
        return None

    if key:
        if key in seen_responses:
            return None
        seen_responses.add(key)
    totals["calls"] += 1
    totals["in_tok"] += int(usage.get("input_tokens") or 0)
    totals["cached_tok"] += int(usage.get("cached_input_tokens") or 0)
    totals["write_tok"] = totals.get("write_tok", 0) + int(usage.get("cache_write_input_tokens") or 0)
    totals["out_tok"] += int(usage.get("output_tokens") or 0)
    totals["reason_tok"] += int(usage.get("reasoning_output_tokens") or 0)
    if kind == "token_usage_record":
        totals["total_tok"] += int(usage.get("total_tokens") or 0)
    return usage


class CodexUsage:
    """Accumulate Codex telemetry identically from a live CLI and from Harbor logs."""

    def __init__(self) -> None:
        self._seen: set[str] = set()
        self._totals = dict(calls=0, in_tok=0, cached_tok=0, write_tok=0, out_tok=0, reason_tok=0, total_tok=0)

    @property
    def calls(self) -> int:
        return self._totals["calls"]

    def add(self, event: dict, *, source_key: str = "") -> dict | None:
        return accumulate_codex_usage_event(event, self._totals, self._seen, source_key)

    def summary(
        self,
        *,
        cli_version: str | None,
        mode: str,
        skills_loaded: list[str] | None,
        skills_activated: list[str],
        min_calls: int = 0,
    ) -> dict:
        return normalize_usage_summary(
            calls=max(self.calls, min_calls),
            input_tokens=self._totals["in_tok"],
            cached_input_tokens=self._totals["cached_tok"],
            cache_write_input_tokens=self._totals["write_tok"],
            output_tokens=self._totals["out_tok"],
            reasoning_output_tokens=self._totals["reason_tok"],
            total_tokens=self._totals["total_tok"],
            inclusive_input=True,
            cli_version=cli_version,
            mode=mode,
            skills_loaded=skills_loaded,
            skills_activated=skills_activated,
        )


def extract_antigravity_usage_dict(
    result: dict | None,
    *,
    cli_version: str | None = None,
    mode: str = "one-shot",
    skills_loaded: list[str] | None = None,
    skills_activated: list[str] | None = None,
    min_calls: int = 1,
) -> dict:
    """Normalize Antigravity CLI result.usage into benchmark-usage.json format."""
    obj = result if isinstance(result, dict) else {}
    usage = obj.get("usage")
    usage = usage if isinstance(usage, dict) else {}
    in_tok = int(usage.get("input_tokens") or usage.get("prompt_tokens") or 0)
    cached_tok = int(
        usage.get("cache_read_tokens")
        or usage.get("cached_input_tokens")
        or usage.get("cache_read_input_tokens")
        or usage.get("cached_tokens")
        or 0
    )
    written_tok = int(usage.get("cache_write_input_tokens") or usage.get("cache_creation_input_tokens") or 0)
    out_tok = int(usage.get("output_tokens") or usage.get("completion_tokens") or 0)
    reason_tok = int(usage.get("thinking_tokens") or usage.get("reasoning_output_tokens") or 0)
    total_tok = int(usage.get("total_tokens") or 0)
    num_turns = max(int(obj.get("num_turns") or 1), min_calls)
    return normalize_usage_summary(
        calls=num_turns,
        input_tokens=in_tok,
        cached_input_tokens=cached_tok,
        cache_write_input_tokens=written_tok,
        output_tokens=out_tok,
        reasoning_output_tokens=reason_tok,
        total_tokens=total_tok,
        inclusive_input=False,
        cli_version=cli_version,
        mode=mode,
        skills_loaded=skills_loaded,
        skills_activated=skills_activated,
    )
