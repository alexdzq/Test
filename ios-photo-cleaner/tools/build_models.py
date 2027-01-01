"""下载并生成识别模型，输出到 models/。

构建时运行一次；程序运行时不联网。所有下载都核对 SHA-256。
用法：python tools/build_models.py [--cache 下载缓存目录]
"""
import argparse
import gzip
import hashlib
import html
import json
import shutil
import urllib.request
import zipfile
from pathlib import Path

import ftfy
import numpy as np
import onnxruntime as ort
import regex as re
from onnxruntime.quantization import QuantType, quantize_dynamic

ROOT = Path(__file__).resolve().parent.parent
CLIP = ("https://clip-as-service.s3.us-east-2.amazonaws.com/"
        "models-436c69702d61732d53657276696365/onnx/ViT-B-32/")
SOURCES = {
    "clip_visual.onnx": (CLIP + "visual.onnx", "06395063c0a5c28b1a8d4bd585261501a878c8f52d1216db6c4cbb651f7c13f1"),
    "clip_textual.onnx": (CLIP + "textual.onnx", "0af04c287a3be2570eaef7a1ef896d81c1989602df67a8905941afed589e545e"),
    "face.onnx": ("https://raw.githubusercontent.com/Linzaer/Ultra-Light-Fast-Generic-"
                  "Face-Detector-1MB/master/models/onnx/version-RFB-320.onnx", "34cd7e60aeff28744c657de7a3dc64e872d506741de66987f3426f2b79f88017"),
    "bpe.gz": ("https://raw.githubusercontent.com/openai/CLIP/main/clip/"
               "bpe_simple_vocab_16e6.txt.gz", "924691ac288e54409236115652ad4aa250f48203de50a9e4722a6ecd48d6804a"),
    "rapidocr.whl": ("https://files.pythonhosted.org/packages/b7/ef/0df9a58310895ab357f85df67935af6a8fb98f0965c7476cee6fcb966a7e/rapidocr_onnxruntime-1.2.3-py3-none-any.whl", "c707d3a6eb72d13119afe9602d3cc36d8b2a4a4d74e9575cf1b0e67ed6a27819"),
}

# 每个标签由几句描述取平均。键名与 C# 的 Labels 类一一对应。
PROMPTS = {
    "person": ["a photo of a person", "a portrait photo", "a selfie", "a group photo of friends"],
    "child": ["a photo of a baby", "a photo of a young child"],
    "pet": ["a photo of a cat", "a photo of a dog", "a photo of a pet"],
    "travel": ["a landscape photo", "a travel photo of a famous place", "a photo of mountains and sea",
               "a photo of a city street"],
    "food": ["a photo of food on a plate", "a photo of a drink"],
    "event": ["a photo of a party", "a photo of a concert", "a photo of a wedding"],
    "plant": ["a photo of flowers", "a photo of a tree"],
    "object": ["a photo of an object on a table", "a photo of a product", "a photo of a room"],
    "vehicle": ["a photo of a car", "a photo of a motorcycle"],
    "art": ["a photo of a painting in a museum", "a photo of a sculpture"],
    "document": ["a photo of a paper document", "a scanned document", "a photo of a contract",
                 "a photo of a page of printed text"],
    "idcard": ["a photo of an identity card", "a photo of a passport", "a photo of a bank card"],
    "handwriting": ["a photo of handwritten notes", "a photo of a whiteboard with writing"],
    "receipt": ["a photo of a receipt", "a photo of a shipping label on a parcel"],
    "screen": ["a photo of a computer monitor", "a photo of a laptop screen", "a photo of a tv screen",
               "a photo of a screen with moire patterns"],
    "parking": ["a photo of a parking space number in an underground parking garage",
                "a photo of a parking garage pillar"],
    "meme": ["an internet meme with a caption", "a funny sticker with text", "a reaction image meme"],
    "webimage": ["an advertising poster", "a promotional banner with text", "a digital infographic",
                 "a wallpaper illustration"],
    "screenshot": ["a screenshot of a mobile phone app", "a screenshot of a chat conversation",
                   "a screenshot of a website"],
    "accident": ["an accidental photo of the inside of a pocket", "an accidental photo of the floor",
                 "a photo with a finger covering the lens", "an accidental photo of the ground and shoes"],
    "blurry": ["a very blurry out of focus photo", "a photo ruined by motion blur",
               "an unrecognizable blurry image"],
}


def fetch(name: str, cache: Path) -> Path:
    url, want = SOURCES[name]
    path = cache / name
    if not path.exists():
        print("下载", name)
        part = path.with_suffix(".part")
        with urllib.request.urlopen(url) as r, open(part, "wb") as f:
            shutil.copyfileobj(r, f, 1 << 20)
        part.rename(path)
    with open(path, "rb") as f:
        got = hashlib.file_digest(f, "sha256").hexdigest()
    if got != want:
        path.unlink()
        raise SystemExit(f"{name} 校验失败：期望 {want}，实际 {got}")
    return path


class Tokenizer:
    """CLIP 的 BPE 分词（按 openai/CLIP 的公开算法实现）。"""

    def __init__(self, path: Path):
        bs = [*range(33, 127), *range(161, 173), *range(174, 256)]
        cs = bs[:]
        for b in range(256):
            if b not in bs:
                cs.append(256 + len(bs) - 188)
                bs.append(b)
        self.byte = {b: chr(c) for b, c in zip(bs, cs)}
        merges = gzip.open(path).read().decode("utf-8").split("\n")[1:49152 - 256 - 2 + 1]
        merges = [tuple(m.split()) for m in merges]
        vocab = list(self.byte.values())
        vocab += [v + "</w>" for v in vocab] + ["".join(m) for m in merges]
        vocab += ["<|startoftext|>", "<|endoftext|>"]
        self.enc = {v: i for i, v in enumerate(vocab)}
        self.rank = {m: i for i, m in enumerate(merges)}
        self.pat = re.compile(r"'s|'t|'re|'ve|'m|'ll|'d|[\p{L}]+|[\p{N}]|[^\s\p{L}\p{N}]+", re.I)

    def bpe(self, token: str) -> list[str]:
        word = [*token[:-1], token[-1] + "</w>"]
        while len(word) > 1:
            pair = min(zip(word, word[1:]), key=lambda p: self.rank.get(p, 1 << 30))
            if pair not in self.rank:
                break
            out, i = [], 0
            while i < len(word):
                if i + 1 < len(word) and (word[i], word[i + 1]) == pair:
                    out.append(word[i] + word[i + 1])
                    i += 2
                else:
                    out.append(word[i])
                    i += 1
            word = out
        return word

    def __call__(self, text: str) -> list[int]:
        text = html.unescape(ftfy.fix_text(text)).strip().lower()
        ids = [self.enc["<|startoftext|>"]]
        for tok in self.pat.findall(text):
            ids += [self.enc[t] for t in self.bpe("".join(self.byte[b] for b in tok.encode()))]
        return ids + [self.enc["<|endoftext|>"]]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--cache", type=Path, default=ROOT / ".cache")
    args = ap.parse_args()
    args.cache.mkdir(parents=True, exist_ok=True)
    out = ROOT / "models"
    out.mkdir(exist_ok=True)
    ort.set_default_logger_severity(3)
    files = {n: fetch(n, args.cache) for n in SOURCES}

    print("压缩画面识别模型")
    quantize_dynamic(files["clip_visual.onnx"], out / "clip_visual.onnx",
                     weight_type=QuantType.QUInt8, op_types_to_quantize=["MatMul", "Gemm"])
    shutil.copy(files["face.onnx"], out / "face.onnx")

    with zipfile.ZipFile(files["rapidocr.whl"]) as z:
        for src, dst in {"ch_PP-OCRv3_det_infer.onnx": "ocr_det.onnx",
                         "ch_PP-OCRv3_rec_infer.onnx": "ocr_rec.onnx"}.items():
            (out / dst).write_bytes(z.read("rapidocr_onnxruntime/models/" + src))

    print("计算标签向量")
    tok = Tokenizer(files["bpe.gz"])
    sess = ort.InferenceSession(files["clip_textual.onnx"])
    labels = {}
    for key, prompts in PROMPTS.items():
        vecs = []
        for p in prompts:
            ids = np.zeros((1, 77), np.int32)
            t = tok(p)
            ids[0, :len(t)] = t
            mask = (ids != 0).astype(np.int32)
            v = sess.run(None, {"input_ids": ids, "attention_mask": mask})[0][0]
            vecs.append(v / np.linalg.norm(v))
        m = np.mean(vecs, axis=0)
        labels[key] = [round(float(x), 6) for x in m / np.linalg.norm(m)]
    (out / "labels.json").write_text(json.dumps(labels), encoding="utf-8")
    for f in sorted(out.iterdir()):
        print(f"{f.stat().st_size / 1e6:8.1f} MB  {f.name}")


if __name__ == "__main__":
    main()
