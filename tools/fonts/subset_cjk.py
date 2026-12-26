#!/usr/bin/env python3
"""터미널용 CJK 글꼴(Assets/CjkFonts/NotoSansMonoCJKkr-Regular.otf) 만들기 — 앱이 꺼내 쓸 수 있는 글자만 남긴다.

원본(65,535 글리프, 15.6MB)에는 앱이 그리지 못하는 것이 절반이 넘는다: Pretendard 가 먼저 그리는 한글, 지역별 모양,
세로쓰기. 터미널은 글자표(cmap)로만 글리프를 꺼내므로(TerminalFonts.cs) 이것들을 빼도 화면은 같다.
TerminalFonts.cs 의 찾는 순서·범위나 앞에 있는 글꼴을 바꾸면 다시 만든다.

쓰는 법(fontTools 필요):
  curl -LO https://github.com/notofonts/noto-cjk/raw/Sans2.004/Sans/Mono/NotoSansMonoCJKkr-Regular.otf
  python3 tools/fonts/subset_cjk.py NotoSansMonoCJKkr-Regular.otf
"""
import pathlib
import sys

from fontTools import subset
from fontTools.ttLib import TTFont

ASSETS = pathlib.Path(__file__).resolve().parents[2] / "ProxmoxClient.UI/Assets"
SYMBOLS = ["NotoSansMath-Regular", "NotoSansSymbols-Regular", "NotoSansSymbols2-Regular", "SymbolsNerdFontMono-Regular"]

# TerminalFonts.IsCjkRange 와 같게(1F200..1F2FF 는 이모지로 먼저 빠져 이 글꼴까지 오지 않는다)
RANGES = [(0x1100, 0x11FF), (0x2E80, 0x9FFF), (0xA960, 0xA97F), (0xAC00, 0xD7FF), (0xF900, 0xFAFF), (0xFE30, 0xFE4F),
          (0xFF00, 0xFFEF), (0x20000, 0x3FFFF)]


def chars(path):
    return set(TTFont(path, lazy=True).getBestCmap())


def needed(source):
    """앞 글꼴에 없어 이 글꼴까지 오는 글자. 터미널 글꼴(JetBrains Mono)은 빼고 센다."""
    cjk = {c for c in chars(source) if any(a <= c <= b for a, b in RANGES)}
    symbols = set().union(*(chars(ASSETS / f"TerminalFonts/{name}.ttf") for name in SYMBOLS))
    regular = chars(ASSETS / "Fonts/Pretendard-Regular.otf") | chars(ASSETS / "TerminalFonts/DejaVuSansMono.ttf")
    bold = chars(ASSETS / "Fonts/Pretendard-Bold.otf") | chars(ASSETS / "TerminalFonts/DejaVuSansMono-Bold.ttf")
    return cjk - ((regular & bold) | symbols)


def main():
    source = sys.argv[1]
    options = subset.Options()
    options.layout_features = []
    options.drop_tables += ["GSUB", "GPOS", "GDEF", "BASE", "VORG", "vhea", "vmtx", "DSIG"]
    options.name_IDs = ["*"]  # 저작권·라이선스 글을 남긴다
    options.name_languages = ["*"]
    options.notdef_outline = True
    options.recalc_timestamp = False

    font = subset.load_font(source, options)
    unicodes = needed(source)
    subsetter = subset.Subsetter(options)
    subsetter.populate(unicodes=unicodes)
    subsetter.subset(font)
    out = ASSETS / "CjkFonts/NotoSansMonoCJKkr-Regular.otf"
    subset.save_font(font, str(out), options)
    print(f"글자 {len(unicodes):,}개, {out.stat().st_size / 2**20:.1f}MB")


if __name__ == "__main__":
    main()
