"""Run one set serially. Never include transport or configuration details in diagnostics."""
import argparse
import http.client
import json
import os
from pathlib import Path
import time
from urllib.parse import urlsplit

from prompts import messages


def settings(args):
    if args.provider:
        providers = json.loads((Path.home() / ".pi/agent/models.json").read_text())["providers"]
        provider = providers[args.provider]
        base = provider["baseUrl"]
        model = args.model or provider["models"][0]["id"]
        key = provider.get("apiKey", "")
        if key.startswith("!"):
            raise ValueError  # No shell expansion.
        key = os.environ.get(key, key) if key else ""
    else:
        base, model, key = args.base, args.model, os.environ.get("AI_TRIAL_KEY", "")
    url = urlsplit(base)
    if (url.scheme not in ("http", "https") or not url.hostname or url.username is not None
            or url.query or url.fragment or not isinstance(model, str) or not model
            or not isinstance(key, str) or "\r" in key or "\n" in key):
        raise ValueError
    return url, model, key


def request(url, path, body=None, key="", timeout=90):
    # A direct connection never forwards credentials on a redirect.
    connection = http.client.HTTPSConnection if url.scheme == "https" else http.client.HTTPConnection
    conn = connection(url.hostname, url.port, timeout=timeout)
    headers = {"Content-Type": "application/json"}
    if key:
        headers["Authorization"] = "Bearer " + key
    try:
        conn.request("GET" if body is None else "POST", path, body, headers)
        response = conn.getresponse()
        if response.status != 200:
            raise ValueError
        return response.read(2_000_000).decode("utf-8")
    finally:
        conn.close()


def available(url):
    metrics = request(url, "/metrics", timeout=2)
    counts = {"vllm:num_requests_waiting": [], "vllm:num_requests_waiting_by_reason": []}
    for line in metrics.splitlines():
        name = line.partition("{")[0].partition(" ")[0]
        if name in counts:
            value = float(line.rsplit(None, 1)[-1])
            if not value.is_integer() or value < 0:
                return False
            counts[name].append(value)
    series = counts["vllm:num_requests_waiting"] or counts["vllm:num_requests_waiting_by_reason"]
    return bool(series) and sum(series) <= 3


def complete(config, kind, case, shared=False):
    url, model, key = config
    body = json.dumps(dict(model=model, messages=messages(kind, case), stream=False,
                           temperature=0.6 if kind == "A" else 0.2, max_tokens=4096)).encode()
    started = time.monotonic()
    row = dict(id=case["id"], raw=None, tokens=None)
    for attempt in (1, 2):
        row["attempts"] = attempt
        try:
            if shared and not available(url):
                row["error"] = "queue unavailable"
                break
            response = json.loads(request(url, url.path.rstrip("/") + "/chat/completions", body, key))
            raw = response["choices"][0]["message"]["content"]
            if not isinstance(raw, str) or not raw.strip() or (key and key in raw):
                raise ValueError
            usage = response.get("usage") or {}
            row["tokens"] = {k: usage[k] for k in ("prompt_tokens", "completion_tokens", "total_tokens")
                             if type(usage.get(k)) is int}
            row["raw"] = raw
            break
        except Exception:
            # Even an HTTP exception or malformed server reply may echo credentials.
            if attempt == 2:
                row["error"] = "request failed"
    row["seconds"] = round(time.monotonic() - started, 3)
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--provider")
    source.add_argument("--base")
    parser.add_argument("--model")
    parser.add_argument("--set", choices="AB", required=True)
    parser.add_argument("--no-queue-check", action="store_true", help="for a gateway without /metrics; still one request at a time")
    args = parser.parse_args()
    if args.base and not args.model:
        parser.error("--base requires --model")
    try:
        config = settings(args)
    except Exception:
        parser.error("Cannot load provider or model settings")
    cases = json.loads(Path("situations.json").read_text(encoding="utf-8"))[args.set]
    with open(f"answers-{args.set}.jsonl", "w", encoding="utf-8") as out:
        for case in cases:
            row = complete(config, args.set, case, args.provider == "l40" and not args.no_queue_check)
            print(json.dumps(row), file=out, flush=True)
            print(case["id"], row.get("error", "ok"), row["seconds"], "s", flush=True)


if __name__ == "__main__":
    main()
