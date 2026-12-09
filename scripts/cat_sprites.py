#!/usr/bin/env python3
"""고양이 픽셀아트 스프라이트 생성기 (외부 라이브러리 없이 PNG 저장).

그림은 아래 문자 격자로 정의한다. 얼굴·몸은 왼쪽 절반만 그리고 좌우 대칭으로 펼친 뒤,
꼬리처럼 대칭이 아닌 부분을 덧그린다.

    python3 scripts/cat_sprites.py            # src/StoreWatcher/Assets/Cat/*.png 생성
    python3 scripts/cat_sprites.py --preview out.png   # 모든 프레임을 한 장으로 미리보기

디자이너 그림으로 바꾸려면 같은 이름의 PNG(배경 투명)로 Assets/Cat/ 파일만 교체하면 된다.
"""
import os
import struct
import sys
import zlib

SCALE = 4  # 1픽셀 → 4x4 (선명한 픽셀아트 유지)

PALETTE = {
    ".": None,
    "K": (74, 52, 46),      # 외곽선
    "O": (247, 178, 103),   # 주황 털
    "D": (226, 128, 62),    # 줄무늬
    "W": (255, 248, 236),   # 흰 털
    "P": (246, 150, 170),   # 귀 안쪽·코
    "E": (52, 40, 40),      # 눈동자
    "H": (255, 255, 255),   # 눈 반짝임
    "C": (252, 190, 196),   # 볼터치
    "M": (232, 110, 130),   # 벌린 입
}

# 왼쪽 절반 14칸 (오른쪽은 거울 대칭)
BASE_LEFT = [
    ".....K........",  # 0
    "....KOK.......",  # 1
    "....KPOK......",  # 2
    "...KPPOOKKKKKK",  # 3
    "...KPPOOOOOOOO",  # 4
    "..KOPOOOOOODOD",  # 5
    "..KOOOOOOOOOOD",  # 6
    ".KOOOOOOOOOOOO",  # 7
    ".KOOOOOEEOOOOO",  # 8  눈 (반짝임은 FIX_PIXELS 에서)
    ".KOOOOOEEOOOOO",  # 9
    ".KOOOOOEEOOOOP",  # 10 코
    ".KOCCOOOOOOWWK",  # 11 볼·입
    ".KOOOOOOOOOKWW",  # 12
    "..KOOOOOOOOOOW",  # 13
    "...KKKOOOOWWWW",  # 14
    ".....KOOOOWWWW",  # 15
    "....KOOOOOWWWW",  # 16
    "....KODOOOWWWW",  # 17
    "....KOODOOWWWW",  # 18
    "....KOOOOWWKWW",  # 19 앞발
    "....KOOOOWWKWW",  # 20
    ".....KKKKKKKKK",  # 21
]

W_HALF = 14
OFFSET = 1          # 캔버스 왼쪽 여백
CANVAS_W = 34       # 오른쪽은 꼬리 자리
CANVAS_H = 24       # 위쪽 2줄은 뛰어오를 여유
TOP = 2


def mirror(rows):
    out = []
    for r in rows:
        assert len(r) == W_HALF, r
        out.append(r + r[::-1])
    return out


def with_rows(rows, repl):
    rows = list(rows)
    for i, r in repl.items():
        rows[i] = r
    return rows


# 눈·입 표정 (왼쪽 절반 행 교체)
FACES = {
    "normal": {},
    "blink": {
        8: ".KOOOOOOOOOOOO",
        9: ".KOOOOOOOOOOOO",
        10: ".KOOOOOEEOOOOP",
    },
    "sleep": {
        8: ".KOOOOOOOOOOOO",
        9: ".KOOOOOEOOOOOO",
        10: ".KOOOOOOEEOOOP",
    },
    "happy": {
        8: ".KOOOOOOOOOOOO",
        9: ".KOOOOOOEOOOOO",
        10: ".KOOOOOEOEOOOP",
        12: ".KOOOOOOOOOKMM",
    },
    "alert": {
        7: ".KOOOOOEEOOOOO",
        8: ".KOOOOEEEEOOOO",
        9: ".KOOOOEEEEOOOO",
        10: ".KOOOOOEEOOOOP",
        12: ".KOOOOOOOOOKMM",
    },
}

# 대칭으로 그릴 수 없는 점: 두 눈 모두 왼쪽 위에 반짝임 (대칭 좌표 기준 x, y)
EYE_SHINE = {
    "normal": [(7, 8), (19, 8)],
    "alert": [(7, 8), (19, 8)],
}

# 꼬리 (캔버스 좌표 x, y 목록) – 두 가지 자세
TAIL_A = {
    "K": [(28, 12), (29, 12), (27, 13), (30, 13), (27, 14), (30, 14), (27, 15), (30, 15),
          (27, 16), (30, 16), (26, 17), (29, 17), (25, 18), (28, 18), (25, 19), (27, 19),
          (24, 20), (26, 20), (24, 21), (25, 21)],
    "O": [(28, 13), (29, 13), (28, 14), (29, 14), (28, 15), (28, 16), (29, 16), (27, 17),
          (28, 17), (26, 18), (27, 18), (26, 19), (25, 20)],
    "D": [(29, 15)],
}
TAIL_B = {
    "K": [(30, 11), (31, 11), (29, 12), (32, 12), (29, 13), (32, 13), (29, 14), (31, 14),
          (28, 15), (31, 15), (28, 16), (30, 16), (27, 17), (29, 17), (26, 18), (28, 18),
          (25, 19), (27, 19), (24, 20), (26, 20), (24, 21), (25, 21)],
    "O": [(30, 12), (31, 12), (30, 13), (31, 13), (30, 14), (29, 15), (30, 15), (29, 16),
          (28, 17), (27, 18), (26, 19), (25, 20)],
    "D": [(30, 13)],
}


HEAD_ROWS = 14  # 0~13행이 머리


def frame(face="normal", tail=TAIL_A, dy=0, head_dy=0):
    rows = mirror(with_rows(BASE_LEFT, FACES[face]))
    for x, y in EYE_SHINE.get(face, []):
        rows[y] = rows[y][:x] + "H" + rows[y][x + 1:]
    grid = [["."] * CANVAS_W for _ in range(CANVAS_H)]
    # 몸을 먼저, 머리를 나중에 그려서 머리만 움직여도 겹치는 부분이 자연스럽게
    order = list(range(HEAD_ROWS, len(rows))) + list(range(HEAD_ROWS))
    for y in order:
        r = rows[y]
        for x, ch in enumerate(r):
            yy = y + TOP + dy + (head_dy if y < HEAD_ROWS else 0)
            if ch != "." and 0 <= yy < CANVAS_H:
                grid[yy][x + OFFSET] = ch
    for ch, pts in tail.items():
        for x, y in pts:
            yy = y + TOP + dy
            if 0 <= yy < CANVAS_H and grid[yy][x] == ".":
                grid[yy][x] = ch
    return grid


FRAMES = {
    "idle_0": frame("normal", TAIL_A),
    "idle_1": frame("normal", TAIL_B),
    "blink": frame("blink", TAIL_A),
    "sleep_0": frame("sleep", TAIL_A),
    "sleep_1": frame("sleep", TAIL_A, head_dy=1),
    "alert_0": frame("alert", TAIL_B),
    "alert_1": frame("alert", TAIL_B, dy=-2),
    "happy_0": frame("happy", TAIL_A),
    "happy_1": frame("happy", TAIL_B),
}


def to_rgba(grid, scale):
    h, w = len(grid), len(grid[0])
    rows = []
    for y in range(h):
        line = bytearray()
        for x in range(w):
            c = PALETTE[grid[y][x]]
            px = bytes((0, 0, 0, 0)) if c is None else bytes((*c, 255))
            line += px * scale
        for _ in range(scale):
            rows.append(bytes(line))
    return w * scale, h * scale, rows


def write_png(path, width, height, rows):
    raw = b"".join(b"\x00" + r for r in rows)

    def chunk(tag, data):
        c = tag + data
        return struct.pack(">I", len(data)) + c + struct.pack(">I", zlib.crc32(c) & 0xFFFFFFFF)

    png = b"\x89PNG\r\n\x1a\n"
    png += chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
    png += chunk(b"IDAT", zlib.compress(raw, 9))
    png += chunk(b"IEND", b"")
    with open(path, "wb") as f:
        f.write(png)


def main():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    if len(sys.argv) >= 3 and sys.argv[1] == "--preview":
        # 미리보기: 프레임을 가로로 나열, 회색 바탕
        names = list(FRAMES)
        s = 6
        gap = 2
        w = (CANVAS_W + gap) * len(names)
        sheet = [["bg"] * w for _ in range(CANVAS_H)]
        for i, n in enumerate(names):
            g = FRAMES[n]
            for y in range(CANVAS_H):
                for x in range(CANVAS_W):
                    if g[y][x] != ".":
                        sheet[y][i * (CANVAS_W + gap) + x] = g[y][x]
        PALETTE["bg"] = (205, 215, 225)
        _, _, rows = to_rgba(sheet, s)
        write_png(sys.argv[2], w * s, CANVAS_H * s, rows)
        print("preview:", sys.argv[2])
        return

    out = os.path.join(root, "src", "StoreWatcher", "Assets", "Cat")
    os.makedirs(out, exist_ok=True)
    for name, g in FRAMES.items():
        w, h, rows = to_rgba(g, SCALE)
        write_png(os.path.join(out, f"{name}.png"), w, h, rows)
    print(f"{len(FRAMES)}개 프레임 → {out} ({CANVAS_W * SCALE}x{CANVAS_H * SCALE})")


if __name__ == "__main__":
    main()
