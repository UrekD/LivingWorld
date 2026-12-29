"""Run one round-two set serially with one attempt per situation."""
import argparse
import json
from pathlib import Path
import sys
import time

if not __package__:
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from run import available, request, settings
from round2.check import HERE, LIMIT, situations
from round2.prompts import messages


def complete(config, kind, case, shared=False):
    url, model, key = config
    body = json.dumps(dict(model=model, messages=messages(kind, case), stream=False,
                           temperature=0.6 if kind == "A" else 0.2, max_tokens=4096)).encode()
    started = time.monotonic()
    row = dict(id=case["id"], raw=None, tokens=None, attempts=1)
    try:
        if shared and not available(url):
            row["error"] = "queue unavailable"
        else:
            response = json.loads(request(url, url.path.rstrip("/") + "/chat/completions",
                                          body, key, timeout=LIMIT))
            choice, = response["choices"]
            message = choice["message"]
            raw = message["content"]
            if (not isinstance(raw, str) or not raw.strip() or (key and key in raw)
                    or message.get("tool_calls") or message.get("function_call")
                    or choice.get("finish_reason", "stop") != "stop"):
                raise ValueError
            usage = response.get("usage") or {}
            row["tokens"] = {k: usage[k] for k in ("prompt_tokens", "completion_tokens", "total_tokens")
                             if type(usage.get(k)) is int}
            row["raw"] = raw
    except Exception:
        # Configuration, response and transport errors can echo secrets.
        row["error"] = "request failed"
    row["seconds"] = time.monotonic() - started
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--provider")
    source.add_argument("--base")
    parser.add_argument("--model")
    parser.add_argument("--set", choices="AB", required=True)
    parser.add_argument("--no-queue-check", action="store_true")
    args = parser.parse_args()
    if args.base and not args.model:
        parser.error("--base requires --model")
    try:
        config = settings(args)
    except Exception:
        parser.error("Cannot load provider or model settings")
    with (HERE / f"answers-{args.set}.jsonl").open("w", encoding="utf-8") as out:
        for case in situations(args.set):
            row = complete(config, args.set, case, args.provider == "l40" and not args.no_queue_check)
            print(json.dumps(row), file=out, flush=True)
            print(case["id"], row.get("error", "ok"), round(row["seconds"], 3), "s", flush=True)


if __name__ == "__main__":
    main()
