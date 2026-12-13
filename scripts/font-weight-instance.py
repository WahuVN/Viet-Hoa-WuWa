#!/usr/bin/env python3
"""Offline static font compiler and real-ink verifier for R29."""
import os
import sys
import tempfile
import unicodedata
import shutil
from fontTools.ttLib import TTFont
from fontTools.varLib.instancer import instantiateVariableFont
from fontTools.pens.boundsPen import BoundsPen

def required_chars():
    chars=set("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789đĐ")
    for c in "aăâeêioôơuưyAĂÂEÊIOÔƠUƯY":
        for tone in ("", "\u0300", "\u0301", "\u0303", "\u0309", "\u0323"):
            chars.update(unicodedata.normalize("NFC", c+tone))
    return chars

def verify(font):
    if "fvar" in font:
        raise ValueError("Font is still variable")
    order=font.getGlyphOrder()
    if font["maxp"].numGlyphs != len(order) or len(font["hmtx"].metrics) != len(order):
        raise ValueError("Inconsistent glyph metrics")
    if "vmtx" in font and len(font["vmtx"].metrics) != len(order):
        raise ValueError("Inconsistent vertical glyph metrics")
    cmap=font.getBestCmap() or {}
    glyphs=font.getGlyphSet()
    for c in sorted(required_chars()):
        name=cmap.get(ord(c))
        if not name or name==".notdef":
            raise ValueError("Missing glyph U+%04X" % ord(c))
        pen=BoundsPen(glyphs)
        glyphs[name].draw(pen)
        b=pen.bounds
        if b is None or b[0]>=b[2] or b[1]>=b[3]:
            raise ValueError("Empty glyph U+%04X" % ord(c))

def main():
    args=sys.argv[1:]
    if len(args)==2 and args[0]=="--verify":
        with TTFont(args[1]) as f:
            verify(f)
        print("OK static, real ink: %d chars" % len(required_chars()))
        return
    if len(args)!=3:
        raise ValueError("INPUT OUTPUT WEIGHT or --prepare INPUT OUTPUT")
    prepare=args[0]=="--prepare"
    if prepare:
        source,dest=args[1:]
        weight=None
    else:
        source,dest,weight_text=args
        weight=int(weight_text)
    if os.path.abspath(source)==os.path.abspath(dest):
        raise ValueError("Input and output must differ")
    with TTFont(source,recalcBBoxes=True,recalcTimestamp=False) as font:
        axes={axis.axisTag:axis for axis in font["fvar"].axes} if "fvar" in font else {}
        if weight is not None:
            if "wght" not in axes or not axes["wght"].minValue<=weight<=axes["wght"].maxValue:
                raise ValueError("Weight outside source axis")
        if axes:
            pins={tag:float(axis.defaultValue) for tag,axis in axes.items()}
            if weight is not None:
                pins["wght"]=float(weight)
            instantiateVariableFont(font,pins,inplace=True,optimize=True)
            if "OS/2" in font and "wght" in pins:
                font["OS/2"].usWeightClass=round(pins["wght"])
            if weight is not None and "name" in font:
                for record in font["name"].names:
                    if record.nameID==2:
                        record.string=("Regular" if weight==400 else "Weight "+str(weight)).encode("utf-16-be" if record.isUnicode() else "ascii")
        verify(font)
        os.makedirs(os.path.dirname(os.path.abspath(dest)),exist_ok=True)
        fd,tmp=tempfile.mkstemp(prefix="font-instance-",suffix=".font",dir=os.path.dirname(os.path.abspath(dest)))
        os.close(fd)
        try:
            if axes:
                font.save(tmp)
            else:
                shutil.copyfile(source,tmp)
            with TTFont(tmp) as check:
                verify(check)
                if weight is not None and check["OS/2"].usWeightClass!=weight:
                    raise ValueError("Incorrect instance weight")
            os.replace(tmp,dest)
        finally:
            if os.path.exists(tmp):
                os.unlink(tmp)
    print("OK: %d verified glyphs, static instance" % len(required_chars()))

if __name__=="__main__":
    try:
        main()
    except Exception as exc:
        print("ERROR: "+str(exc),file=sys.stderr)
        sys.exit(1)
