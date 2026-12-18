#!/usr/bin/env python3
"""Write SampleKt.class: Kotlin-shaped names are not legal Java source, so the fixture class is assembled as a class file.

Methods, each spinning for about a second. This JDK's method sampler delivers a sample every few hundred
milliseconds even with a 10 ms period, so a shorter spin is missed.
  compute$default (IILjava/lang/Object;)I
  invokeSuspend (Ljava/lang/Object;)Ljava/lang/Object;
  lambda$compute$0 ()V
  compute$lambda$0 ()V   — a Kotlin 2 lambda (name$lambda$n), not javac's lambda$name$n
"""

import struct
import sys
from pathlib import Path


class ClassFile:
    def __init__(self, name):
        self.name = name
        self.cp = [None]
        self.index = {}
        self.methods = []

    def _add(self, item, wide=False):
        found = self.index.get(item)
        if found is not None:
            return found
        self.cp.append(item)
        at = len(self.cp) - 1
        self.index[item] = at
        if wide:
            self.cp.append(None)
        return at

    def utf(self, text):
        return self._add(("utf", text))

    def cls(self, name):
        return self._add(("class", self.utf(name)))

    def nat(self, name, desc):
        return self._add(("nat", self.utf(name), self.utf(desc)))

    def methodref(self, owner, name, desc):
        return self._add(("ref", self.cls(owner), self.nat(name, desc)))

    def long(self, value):
        return self._add(("long", value), wide=True)

    def method(self, name, desc, code, stack, locals_):
        self.methods.append((name, desc, code, stack, locals_))

    def emit(self):
        this = self.cls(self.name)
        super_ = self.cls("java/lang/Object")
        code_name = self.utf("Code")
        methods = [(self.utf(name), self.utf(desc), code, stack, locals_) for name, desc, code, stack, locals_ in self.methods]
        out = bytearray()
        # Java 6. Later class versions require a StackMapTable at every branch, which this spin does not carry.
        out += struct.pack(">IHH", 0xCAFEBABE, 0, 50)
        out += struct.pack(">H", len(self.cp))
        for item in self.cp[1:]:
            if item is None:
                continue
            kind = item[0]
            if kind == "utf":
                raw = item[1].encode("utf-8")
                out += struct.pack(">BH", 1, len(raw)) + raw
            elif kind == "long":
                out += struct.pack(">Bq", 5, item[1])
            elif kind == "class":
                out += struct.pack(">BH", 7, item[1])
            elif kind == "nat":
                out += struct.pack(">BHH", 12, item[1], item[2])
            elif kind == "ref":
                out += struct.pack(">BHH", 10, item[1], item[2])
            else:
                raise AssertionError(kind)
        out += struct.pack(">HHHH", 0x0021, this, super_, 0)
        out += struct.pack(">H", 0)
        out += struct.pack(">H", len(methods))
        for name, desc, code, stack, locals_ in methods:
            body = struct.pack(">HHI", stack, locals_, len(code)) + code + struct.pack(">HH", 0, 0)
            attr = struct.pack(">HI", code_name, len(body)) + body
            out += struct.pack(">HHH", 0x0009, name, desc) + struct.pack(">H", 1) + attr
        out += struct.pack(">H", 0)
        return bytes(out)


def u2(value):
    return bytes(((value >> 8) & 0xFF, value & 0xFF))


def timed_spin(end_local, nano, limit, after):
    """Spin until System.nanoTime() passes the limit stored as a long in end_local, then run after."""
    code = bytearray()

    def emit(*parts):
        code.extend(parts)

    def patch(at, delta):
        code[at : at + 2] = u2(delta & 0xFFFF)

    emit(0xB8, *u2(nano))
    emit(0x14, *u2(limit))
    emit(0x61)  # ladd
    emit(0x3F + end_local if end_local <= 3 else 0x37)
    if end_local > 3:
        emit(end_local)
    loop = len(code)
    emit(0xB8, *u2(nano))
    emit(0x1E + end_local if end_local <= 3 else 0x16)
    if end_local > 3:
        emit(end_local)
    emit(0x94)  # lcmp
    if_at = len(code)
    emit(0x9C, 0, 0)  # ifge done
    goto_at = len(code)
    emit(0xA7, 0, 0)  # goto loop
    done = len(code)
    patch(if_at + 1, done - if_at)
    patch(goto_at + 1, loop - goto_at)
    code += after
    return bytes(code)


def main():
    dest = Path(sys.argv[1] if len(sys.argv) > 1 else "SampleKt.class")
    cls = ClassFile("SampleKt")
    nano = cls.methodref("java/lang/System", "nanoTime", "()J")
    limit = cls.long(1_000_000_000)
    cls.method(
        "compute$default",
        "(IILjava/lang/Object;)I",
        timed_spin(3, nano, limit, bytes([0x1A, 0xAC])),
        stack=4,
        locals_=5,
    )
    cls.method(
        "invokeSuspend",
        "(Ljava/lang/Object;)Ljava/lang/Object;",
        timed_spin(1, nano, limit, bytes([0x2A, 0xB0])),
        stack=4,
        locals_=3,
    )
    cls.method(
        "lambda$compute$0",
        "()V",
        timed_spin(0, nano, limit, bytes([0xB1])),
        stack=4,
        locals_=2,
    )
    cls.method(
        "compute$lambda$0",
        "()V",
        timed_spin(0, nano, limit, bytes([0xB1])),
        stack=4,
        locals_=2,
    )
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_bytes(cls.emit())
    print(f"wrote {dest} ({dest.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
