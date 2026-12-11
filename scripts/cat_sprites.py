#!/usr/bin/env python3
"""고양이 픽셀아트 스프라이트 생성기 (외부 라이브러리 없이 PNG 저장).

그림은 아래 문자 격자로 정의한다. 얼굴·몸은 왼쪽 절반만 그리고 좌우 대칭으로 펼친 뒤,
꼬리처럼 대칭이 아닌 부분을 덧그린다.

    python3 scripts/cat_sprites.py            # src/StoreWatcher/Assets/Cat/<스킨>/*.png 생성 (스킨마다)
    python3 scripts/cat_sprites.py --preview out.png   # 모든 스킨·프레임을 한 장으로 미리보기

스킨은 같은 그림에 털 색(팔레트)만 바꾼 것이다. 새 스킨은 SKINS 에 추가하고,
앱의 CatSkins.BuiltIn 목록에도 같은 id 로 넣는다.
디자이너 그림은 앱에서 '내 그림 폴더'로 바로 쓸 수 있다 (같은 이름의 PNG, 배경 투명).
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

BASE_PALETTE = dict(PALETTE)

# 스킨: 기본 팔레트(치즈)에서 바꿀 색만 (id → 이름, 바꿀 색)
SKINS = {
    "cheese": ("치즈", {}, "cat"),
    "mackerel": ("고등어", {"O": (168, 172, 180), "D": (98, 104, 116)}, "cat"),
    "russian": ("러시안블루", {"O": (136, 148, 170), "D": (118, 130, 152), "E": (70, 150, 96)}, "cat"),
    "tuxedo": ("턱시도", {"K": (24, 22, 28), "O": (66, 64, 74), "D": (50, 48, 58), "E": (236, 196, 70),
                          "P": (236, 140, 160)}, "cat"),
    "white": ("흰둥이", {"O": (252, 249, 244), "D": (226, 222, 214), "W": (255, 255, 255), "E": (70, 120, 190)}, "cat"),
    "retriever": ("리트리버", {"K": (96, 62, 38), "O": (232, 180, 100), "D": (196, 132, 62),
                               "W": (250, 230, 188), "E": (50, 34, 28)}, "retriever"),
    "corgi": ("웰시코기", {"K": (90, 56, 36), "O": (236, 150, 74), "D": (206, 116, 52),
                          "W": (255, 249, 238), "P": (246, 178, 168), "E": (50, 34, 28)}, "corgi"),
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

# 눈 반짝임: 두 눈 모두 바깥쪽 위 (좌우 대칭, 대칭 좌표 기준 x, y)
EYE_SHINE = {
    "normal": [(7, 8), (20, 8)],
    "alert": [(7, 8), (20, 8)],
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

# ── 강아지 머리 (왼쪽 절반 0~13행). 눈은 고양이와 같은 자리(7~8칸, 8~10행), 코는 가운데 ──
RETRIEVER_HEAD = [
    "..............",  # 0
    "..............",  # 1
    "........KKKKKK",  # 2  좁은 정수리
    "....KKKKOOOOOO",  # 3  귀가 머리 위 모서리에 붙음
    "..KKDDDKOOOOOO",  # 4
    ".KDDDDKOOOOOOO",  # 5
    "KDDDDKOOOOOOOO",  # 6  아래로 갈수록 얼굴이 넓어짐, 귀는 얼굴 옆으로 길게
    "KDDDKOOOOOOOOO",  # 7
    "KDDDKOOEEOOOOO",  # 8  눈
    "KDDDKOOEEOOOOO",  # 9
    "KDDDKOOEEOOOKK",  # 10 코
    ".KDKKCOOOOWWWK",  # 11 귀 끝·주둥이·입
    "..K.KOOOOOWKWW",  # 12
    "....KKOOOOWWWW",  # 13
]
CORGI_HEAD = [
    "..K...........",  # 0  큰 귀 (넓고 쫑긋)
    ".KOK..........",  # 1
    ".KPOK.........",  # 2
    ".KPPOK........",  # 3
    ".KPPPOKKKKKKKK",  # 4  정수리
    ".KPPPOOOOOOOWW",  # 5  이마 흰 줄
    ".KOOOOOOOOOOWW",  # 6
    ".KOOOOOOOOOOWW",  # 7
    ".KOOOOOEEOOOWW",  # 8  눈
    ".KOOOOOEEOOOWW",  # 9
    ".KOOOOOEEOOWKK",  # 10 코
    ".KOCCOOOWWWWWK",  # 11 흰 주둥이·입
    ".KOOOOWWWWWKWW",  # 12
    "..KOOWWWWWWWWW",  # 13
]
# 코기 꼬리: 짧은 꼬리를 살랑
NUB_A = {"K": [(25, 15), (26, 15), (27, 16), (27, 17), (26, 18), (25, 18)],
         "O": [(25, 16), (26, 16), (25, 17), (26, 17)]}
NUB_B = {"K": [(25, 14), (26, 14), (27, 14), (28, 15), (28, 16), (27, 17), (25, 17), (26, 17)],
         "O": [(25, 15), (26, 15), (27, 15), (25, 16), (26, 16), (27, 16)]}

SPECIES = {
    # 머리, 꼬리 2개, 몸 줄무늬 유지 여부
    "cat": (BASE_LEFT[:HEAD_ROWS], (TAIL_A, TAIL_B), True),
    "retriever": (RETRIEVER_HEAD, (TAIL_A, TAIL_B), False),
    "corgi": (CORGI_HEAD, (NUB_A, NUB_B), False),
}
species = "cat"


def apply_face(rows, face):
    """표정 = 눈 자리(5~10칸, 7~10행)와 벌린 입(12행 12~13칸)만 바꿈 → 동물마다 코·무늬는 그대로"""
    rows = list(rows)
    for y, src in FACES[face].items():
        r = list(rows[y])
        if 7 <= y <= 10:
            for x in range(5, 11):
                if r[x] in "OE":
                    r[x] = "E" if src[x] in "EH" else "O"
        if y == 12:
            for x in (12, 13):
                if src[x] == "M":
                    r[x] = "M"
        rows[y] = "".join(r)
    return rows


def frame(face="normal", tail=0, dy=0, head_dy=0):
    head, tails, stripes = SPECIES[species]
    body = BASE_LEFT[HEAD_ROWS:]
    if not stripes:
        body = [r.replace("D", "O") for r in body]
    tail = tails[tail]
    rows = mirror(apply_face(head + body, face))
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


def build_frames():
    return {
        "idle_0": frame("normal", 0),
        "idle_1": frame("normal", 1),
        "blink": frame("blink", 0),
        "sleep_0": frame("sleep", 0),
        "sleep_1": frame("sleep", 0, head_dy=1),
        "alert_0": frame("alert", 1),
        "alert_1": frame("alert", 1, dy=-2),
        "happy_0": frame("happy", 0),
        "happy_1": frame("happy", 1),
    }


FRAMES = build_frames()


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


def use_skin(skin_id):
    """PALETTE 를 기본값으로 되돌린 뒤 스킨 색을 덮어쓰고, 동물(머리 모양)을 바꿔 FRAMES 를 다시 만듦"""
    global species, FRAMES
    PALETTE.clear()
    PALETTE.update(BASE_PALETTE)
    PALETTE.update(SKINS[skin_id][1])
    species = SKINS[skin_id][2]
    FRAMES = build_frames()


def main():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    if len(sys.argv) >= 3 and sys.argv[1] == "--preview":
        # 미리보기: 스킨마다 한 줄, 프레임을 가로로 나열, 회색 바탕
        names = list(FRAMES)
        s = 4
        gap = 2
        w = (CANVAS_W + gap) * len(names)
        all_rows = []
        for skin_id in SKINS:
            use_skin(skin_id)
            sheet = [["bg"] * w for _ in range(CANVAS_H + gap)]
            for i, n in enumerate(names):
                g = FRAMES[n]
                for y in range(CANVAS_H):
                    for x in range(CANVAS_W):
                        if g[y][x] != ".":
                            sheet[y][i * (CANVAS_W + gap) + x] = g[y][x]
            PALETTE["bg"] = (205, 215, 225)
            _, _, rows = to_rgba(sheet, s)
            all_rows.extend(rows)
        write_png(sys.argv[2], w * s, len(all_rows), all_rows)
        print("preview:", sys.argv[2])
        return

    for skin_id, (label, _, _) in SKINS.items():
        use_skin(skin_id)
        out = os.path.join(root, "src", "StoreWatcher", "Assets", "Cat", skin_id)
        os.makedirs(out, exist_ok=True)
        for name, g in FRAMES.items():
            w, h, rows = to_rgba(g, SCALE)
            write_png(os.path.join(out, f"{name}.png"), w, h, rows)
        print(f"{label}({skin_id}): {len(FRAMES)}개 프레임 → {out}")


if __name__ == "__main__":
    main()
