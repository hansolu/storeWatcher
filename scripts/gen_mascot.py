#!/usr/bin/env python3
"""OpenAI 이미지 모델로 화면 캐릭터 시안 생성 (시험용).

키는 파일에서 읽고 화면에 출력하지 않는다. api.openai.com 으로만 보낸다.

    python3 -I scripts/gen_mascot.py <키 파일 또는 .env> <출력 폴더> [캐릭터 ...]

키 파일은 키 한 줄, 또는 OPENAI_API_KEY=... 줄이 있는 .env (다른 줄은 읽지 않음).

캐릭터: SUBJECTS 의 이름 (생략하면 전부). 캐릭터마다 이미지 1장 (투명 배경 PNG).
"""
import base64
import json
import os
import sys
import urllib.error
import urllib.request

MODEL = "gpt-image-2.6-sunburst"

COMMON = (
    "8-bit retro game sprite in NES style: a tiny sprite drawn on a very low resolution grid of about 32x24 pixels, "
    "then scaled up with huge chunky square pixels clearly visible. Blocky, stiff, geometric silhouette made of straight "
    "horizontal and vertical pixel steps, no curves, no anti-aliasing, no gradients, no shading, no fur detail. "
    "Limited palette of 4 to 6 flat colors with a 1-pixel dark outline. Sitting, front view, facing the viewer, full body, "
    "Eyes: two identical tiny vertical eyes, each exactly 1 pixel wide and 2 pixels tall, solid dark, perfectly "
    "symmetric left and right, same size, no eye highlights, no big round eyes. Fully transparent background, no glow, no shadow, no ground, no text. "
    "Wide 3:2 framing with the animal on the left and its tail on the right."
)
SUBJECTS = {
    "retriever": "A golden retriever puppy: narrow forehead, long floppy ears hanging beside the face, golden fur, cream muzzle and chest, fluffy tail.",
    "corgi": "A Pembroke welsh corgi: big upright pointed ears, orange fur, white blaze on the forehead, white muzzle and chest, short stubby tail.",
    "calico": "A calico kitten: white fur with orange and black patches on the head and back, pink nose, green eyes, long tail.",
    "siamese": "A siamese kitten: cream body, dark brown points on the ears, face mask, paws and tail, bright blue eyes.",
    "cheese": "A bright butter-yellow tabby kitten: light warm yellow fur (not orange) with slightly deeper yellow stripes on the forehead and back, cream muzzle and chest, pink nose, long striped tail.",
    "dachshund": "A dachshund puppy: reddish brown short fur, long snout with a black nose, long floppy ears, long body and very short legs, long thin tail.",
    "fold": "A scottish fold kitten: soft gray fur, small ears folded down flat on a round head, round copper eyes, chubby body, thick tail.",
    "forest": "A norwegian forest kitten: fluffy long brown tabby fur with stripes, white chest ruff, ear tufts, green eyes, big bushy tail.",
}


def read_key(path):
    text = open(path, encoding="utf-8").read()
    for line in text.splitlines():
        line = line.strip()
        if line.startswith("OPENAI_API_KEY="):
            return line.split("=", 1)[1].strip().strip('"').strip("'")
    if "=" not in text:
        return text.strip()
    raise SystemExit("키 파일에 OPENAI_API_KEY= 줄이 없어요.")


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        return 2
    key = read_key(sys.argv[1])
    out = sys.argv[2]
    os.makedirs(out, exist_ok=True)
    names = sys.argv[3:] or list(SUBJECTS)
    for name in names:
        body = json.dumps({
            "model": MODEL,
            "prompt": SUBJECTS[name] + " " + COMMON,
            "size": "1536x1024",
            "quality": "high",
            "background": "transparent",
            "output_format": "png",
            "n": 1,
        }).encode()
        req = urllib.request.Request(
            "https://api.openai.com/v1/images/generations", data=body,
            headers={"Authorization": f"Bearer {key}", "Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(req, timeout=300) as r:
                data = json.load(r)
        except urllib.error.HTTPError as e:
            msg = e.read().decode("utf-8", "replace")
            try:
                msg = json.loads(msg)["error"]["message"]
            except Exception:
                msg = msg[:300]
            print(f"{name}: 실패 ({e.code}) {msg}")
            continue
        path = os.path.join(out, f"{name}.png")
        with open(path, "wb") as f:
            f.write(base64.b64decode(data["data"][0]["b64_json"]))
        print(f"{name}: {path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
