"""Compares Whisper setups on a voice test's recordings (Bridge/logs/voicetest/<date_time>/, made with the
control page's Voice test; researchers' own voices only, never participants').

For each model and beam size it starts a whisper.cpp server on a spare port and transcribes every clip (the
last take of each phrase) the way the bridge does: a plain pass, then, when that found speech, a pass with
the object names as a prompt. It reports, per setup, the word error rate against the phrases (commands and
talk apart, numbers written either way counting the same), how many phrases came out exactly, and the time
per clip, and lists the phrases each setup got wrong. What each setup heard goes in the folder too
(eval_<model>_beam<N>.csv).

    python Bridge/tools/voicetest_eval.py                       # the newest recordings, every model found
    python Bridge/tools/voicetest_eval.py <folder> --beams 1 5  # a given folder; greedy and beam size 5

Models are looked for in Bridge/whisper/ (ggml-*.bin) and Assets/StreamingAssets/ggml-base.bin; the server
is the one the bridge uses (the CUDA build in Bridge/whisper/ when it's there).
"""
import argparse, csv, glob, json, os, re, statistics, subprocess, sys, time, urllib.request, uuid

HERE = os.path.dirname(os.path.abspath(__file__))
BRIDGE = os.path.dirname(HERE)
PROJECT = os.path.dirname(BRIDGE)
sys.path.insert(0, BRIDGE)
import rovr_bridge as bridge  # noqa: E402  (find_whisper_server, is_speech)

PROMPT = ("Tree, pond, rock, plant, bookshelf, fridge, armchair, sofa, TV, dining table, bed, desk, stove, kitchen island, "
          "nightstand, wardrobe, coffee table, door, marker, red flag, blue lamp, wall.")
NUMBERS = {w: i for i, w in enumerate("zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen "
                                      "fifteen sixteen seventeen eighteen nineteen".split())}
TENS = {"twenty": 20, "thirty": 30, "forty": 40, "fifty": 50, "sixty": 60, "seventy": 70, "eighty": 80, "ninety": 90}


def words(text):
    """Lower case, no punctuation, numbers as digits ("forty five" = "45"), "okay" = "ok"."""
    ws = re.sub(r"[^a-z0-9' ]+", " ", text.lower().replace("-", " ")).split()
    out, i = [], 0
    while i < len(ws):
        w = ws[i]
        if w in TENS:
            n = TENS[w]
            if i + 1 < len(ws) and ws[i + 1] in NUMBERS and NUMBERS[ws[i + 1]] < 10:
                n += NUMBERS[ws[i + 1]]; i += 1
            out.append(str(n))
        elif w in NUMBERS:
            out.append(str(NUMBERS[w]))
        elif w == "hundred" and out and out[-1].isdigit():
            out[-1] = str(int(out[-1]) * 100)
        else:
            out.append({"okay": "ok"}.get(w, w))
        i += 1
    return out


def errors(ref, hyp):
    """Word-level edit distance."""
    d = list(range(len(hyp) + 1))
    for i, r in enumerate(ref, 1):
        prev, d[0] = d[0], i
        for j, h in enumerate(hyp, 1):
            prev, d[j] = d[j], min(d[j] + 1, d[j - 1] + 1, prev + (r != h))
    return d[len(hyp)]


def post(port, wav, fields):
    b = uuid.uuid4().hex
    body = b"".join(f'--{b}\r\nContent-Disposition: form-data; name="{k}"\r\n\r\n{v}\r\n'.encode() for k, v in fields.items())
    body += f'--{b}\r\nContent-Disposition: form-data; name="file"; filename="a.wav"\r\nContent-Type: audio/wav\r\n\r\n'.encode() + wav + f"\r\n--{b}--\r\n".encode()
    req = urllib.request.Request(f"http://127.0.0.1:{port}/inference", data=body, method="POST",
                                 headers={"Content-Type": "multipart/form-data; boundary=" + b})
    with urllib.request.urlopen(req, timeout=300) as r:
        return json.loads(r.read()).get("text", "").strip()


def transcribe(port, wav, beam):
    """The bridge's two passes: plain, then with the object names when speech was found."""
    fields = {"response_format": "json", "temperature": "0.0"}
    if beam > 1:
        fields["beam_size"] = str(beam)
    started = time.perf_counter()
    text = post(port, wav, fields)
    if bridge.is_speech(text):
        prompted = post(port, wav, dict(fields, prompt=PROMPT))
        if bridge.is_speech(prompted):
            text = prompted
    return text, time.perf_counter() - started


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("folder", nargs="?", help="a voice test folder (default: the newest in Bridge/logs/voicetest/)")
    ap.add_argument("--beams", type=int, nargs="+", default=[1, 5])
    ap.add_argument("--models", nargs="*", help="model files (default: every ggml-*.bin found)")
    ap.add_argument("--port", type=int, default=8799)
    args = ap.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")

    folder = args.folder or max((d for d in glob.glob(os.path.join(BRIDGE, "logs", "voicetest", "*")) if os.path.isdir(d)
                                 and glob.glob(os.path.join(d, "*.wav"))), key=os.path.getmtime)
    rows = list(csv.DictReader(open(os.path.join(folder, "phrases.csv"), encoding="utf-8")))
    last = {}
    for r in rows:
        last[int(r["index"])] = r  # the last take of each phrase
    clips = [(i, r["kind"], r["expected"], open(os.path.join(folder, r["file"]), "rb").read()) for i, r in sorted(last.items())]
    models = [os.path.abspath(m) for m in args.models] if args.models else sorted(set(glob.glob(os.path.join(BRIDGE, "whisper", "ggml-*.bin")) +
                                       glob.glob(os.path.join(PROJECT, "Assets", "StreamingAssets", "ggml-base.bin"))))
    exe = bridge.find_whisper_server(None)
    print(f"{len(clips)} clips from {folder}\nserver: {exe}\n")

    results = []
    for model in models:
        log = open(os.path.join(folder, "eval_server.txt"), "w", encoding="utf-8")
        server = subprocess.Popen([exe, "-m", model, "-l", "en", "-nt", "--host", "127.0.0.1", "--port", str(args.port)],
                                  cwd=os.path.dirname(exe), stdout=log, stderr=subprocess.STDOUT)
        try:
            for _ in range(240):
                if bridge.answers(f"http://127.0.0.1:{args.port}"): break
                time.sleep(0.5)
            transcribe(args.port, clips[0][3], 1)  # warm-up
            for beam in args.beams:
                got = []
                for i, kind, expected, wav in clips:
                    text, seconds = transcribe(args.port, wav, beam)
                    got.append((i, kind, expected, text, seconds, errors(words(expected), words(text)), len(words(expected))))
                results.append((os.path.basename(model), beam, got))
                name = os.path.splitext(os.path.basename(model))[0]
                with open(os.path.join(folder, f"eval_{name}_beam{beam}.csv"), "w", encoding="utf-8", newline="") as f:
                    out = csv.writer(f)
                    out.writerow(["index", "kind", "expected", "heard", "seconds", "word_errors"])
                    out.writerows([g[0], g[1], g[2], g[3], f"{g[4]:.3f}", g[5]] for g in got)
        finally:
            server.terminate()
            try: server.wait(10)
            except subprocess.TimeoutExpired: server.kill()
            log.close()

    print(f"{'setup':34} {'WER all':>8} {'commands':>9} {'talk':>6} {'exact':>7} {'median s':>9} {'p90 s':>6}")
    for name, beam, got in results:
        def wer(k):
            sel = [g for g in got if k is None or g[1] == k]
            return 100.0 * sum(g[5] for g in sel) / max(1, sum(g[6] for g in sel))
        times = sorted(g[4] for g in got)
        exact = sum(g[5] == 0 for g in got)
        print(f"{name + ', beam ' + str(beam):34} {wer(None):7.1f}% {wer('command'):8.1f}% {wer('talk'):5.1f}% {exact:4d}/{len(got)} "
              f"{statistics.median(times):9.2f} {times[int(len(times) * 0.9)]:6.2f}")
    for name, beam, got in results:
        wrong = [g for g in got if g[5]]
        print(f"\n{name}, beam {beam}: {len(wrong)} wrong")
        for i, kind, expected, text, seconds, e, n in wrong:
            print(f"  {i:2} {kind:7} {expected!r} -> {text!r}")


if __name__ == "__main__":
    main()
