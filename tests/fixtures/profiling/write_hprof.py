#!/usr/bin/env python3
"""Write a small deterministic JAVA PROFILE 1.0.2 heap dump (8-byte ids, one 0x1C segment).

The dump is synthetic and self-describing: class dumps name their own fields, so it is not a live HotSpot heap.
It holds a cycle, a diamond (a shared node reached by two paths), a primitive array and an object array, static /
Java-frame / JNI / thread roots, weak, soft, phantom and finalizer referents, and one binary name loaded by two loaders.
Every reference holder, both arrays and both widgets are reachable from a GC root. One object is reachable strongly
and through a weak reference; another is reachable only through a weak reference. The object array holds only nodes.
"""

import struct
import sys
from pathlib import Path

STRING = 0x01
LOAD_CLASS = 0x02
HEAP_SEGMENT = 0x1C
HEAP_END = 0x2C

ROOT_JNI_GLOBAL = 0x01
ROOT_JNI_LOCAL = 0x02
ROOT_JAVA_FRAME = 0x03
ROOT_STICKY_CLASS = 0x05
ROOT_THREAD_OBJECT = 0x08

CLASS_DUMP = 0x20
INSTANCE_DUMP = 0x21
OBJECT_ARRAY = 0x22
PRIMITIVE_ARRAY = 0x23

OBJECT = 2
INT = 10


def u1(value):
    return struct.pack(">B", value)


def u2(value):
    return struct.pack(">H", value)


def u4(value):
    return struct.pack(">I", value)


def u8(value):
    return struct.pack(">Q", value)


def record(tag, body):
    return u1(tag) + u4(0) + u4(len(body)) + body


class Dump:
    def __init__(self):
        self._next = 1
        self.ids = {}
        self.strings = []

    def ident(self, key):
        found = self.ids.get(key)
        if found is None:
            found = self._next
            self._next += 1
            self.ids[key] = found
        return found

    def string(self, text):
        ident = self.ident(("string", text))
        if text not in {s for _, s in self.strings}:
            self.strings.append((ident, text))
        return ident


def class_dump(cls, super_id, loader, size, statics, fields):
    body = u8(cls) + u4(0) + u8(super_id) + u8(loader) + u8(0) + u8(0) + u8(0) + u8(0)
    body += u4(size) + u2(0) + u2(len(statics))
    for name, typ, raw in statics:
        body += u8(name) + u1(typ) + raw
    body += u2(len(fields))
    for name, typ in fields:
        body += u8(name) + u1(typ)
    return u1(CLASS_DUMP) + body


def instance(obj, cls, data):
    return u1(INSTANCE_DUMP) + u8(obj) + u4(0) + u8(cls) + u4(len(data)) + data


def verify(blob):
    assert blob.startswith(b"JAVA PROFILE 1.0.2\0"), blob[:19]
    assert struct.unpack_from(">I", blob, 19) == (8,)
    at = 31
    strings, loads, segment = {}, [], None
    while at < len(blob):
        tag, _, length = struct.unpack_from(">BII", blob, at)
        at += 9
        data, at = blob[at : at + length], at + length
        if tag == STRING:
            strings[struct.unpack_from(">Q", data)[0]] = data[8:].decode()
        elif tag == LOAD_CLASS:
            serial, cls, _, name = struct.unpack(">IQIQ", data)
            loads.append((cls, strings[name], serial))
        elif tag == HEAP_SEGMENT:
            segment = data
        elif tag == HEAP_END:
            assert length == 0
        else:
            raise AssertionError(hex(tag))
    assert segment is not None
    widgets = [cls for cls, name, _ in loads if name == "app/Widget"]
    assert widgets[0] != widgets[1]
    classes, roots, rooted, instances, arrays = {}, [], [], {}, []
    pos = 0
    while pos < len(segment):
        kind = segment[pos]
        pos += 1
        if kind == ROOT_JNI_GLOBAL:
            obj, _ = struct.unpack_from(">QQ", segment, pos)
            pos += 16
            roots.append(kind)
            rooted.append(obj)
        elif kind in (ROOT_JNI_LOCAL, ROOT_JAVA_FRAME, ROOT_THREAD_OBJECT):
            obj = struct.unpack_from(">Q", segment, pos)[0]
            pos += 16
            roots.append(kind)
            rooted.append(obj)
        elif kind == ROOT_STICKY_CLASS:
            pos += 8
            roots.append(kind)
        elif kind == CLASS_DUMP:
            cls = struct.unpack_from(">Q", segment, pos)[0]
            pos += 8
            pos += 4  # stack
            super_id, loader = struct.unpack_from(">QQ", segment, pos)
            pos += 16
            pos += 8 * 4  # signers, domain, reserved, reserved
            size = struct.unpack_from(">I", segment, pos)[0]
            pos += 4
            pool = struct.unpack_from(">H", segment, pos)[0]
            pos += 2
            assert pool == 0
            statics = struct.unpack_from(">H", segment, pos)[0]
            pos += 2
            for _ in range(statics):
                pos += 8  # name
                typ = segment[pos]
                pos += 1
                pos += 8 if typ == OBJECT else {4: 1, 8: 1, 9: 2, 10: 4, 11: 8, 5: 2, 6: 4, 7: 8}[typ]
            count = struct.unpack_from(">H", segment, pos)[0]
            pos += 2
            fields = []
            for _ in range(count):
                name = struct.unpack_from(">Q", segment, pos)[0]
                typ = segment[pos + 8]
                pos += 9
                fields.append((strings[name], typ))
            classes[cls] = {"super": super_id, "loader": loader, "size": size, "fields": fields}
        elif kind == INSTANCE_DUMP:
            obj = struct.unpack_from(">Q", segment, pos)[0]
            pos += 8 + 4
            cls = struct.unpack_from(">Q", segment, pos)[0]
            pos += 8
            nbytes = struct.unpack_from(">I", segment, pos)[0]
            pos += 4
            instances[obj] = (cls, segment[pos : pos + nbytes])
            pos += nbytes
        elif kind == OBJECT_ARRAY:
            obj = struct.unpack_from(">Q", segment, pos)[0]
            pos += 12
            count = struct.unpack_from(">I", segment, pos)[0]
            pos += 4
            pos += 8  # class
            elements = [struct.unpack_from(">Q", segment, pos + i * 8)[0] for i in range(count)]
            pos += count * 8
            arrays.append((obj, elements))
        elif kind == PRIMITIVE_ARRAY:
            obj = struct.unpack_from(">Q", segment, pos)[0]
            pos += 8 + 4
            count = struct.unpack_from(">I", segment, pos)[0]
            pos += 4
            typ = segment[pos]
            pos += 1
            width = {INT: 4}[typ]
            values = [struct.unpack_from(">I", segment, pos + i * width)[0] for i in range(count)]
            pos += count * width
            arrays.append((obj, "prim", values))
        else:
            raise AssertionError(hex(kind))
    assert pos == len(segment)
    assert set(roots) >= {ROOT_JNI_GLOBAL, ROOT_JNI_LOCAL, ROOT_JAVA_FRAME, ROOT_STICKY_CLASS, ROOT_THREAD_OBJECT}

    def layout(cls):
        fields = []
        while cls:
            fields.extend(classes[cls]["fields"])
            cls = classes[cls]["super"]
        return fields

    def refs(obj):
        cls, data = instances[obj]
        values, at = [], 0
        for _, typ in layout(cls):
            assert typ == OBJECT
            values.append(struct.unpack_from(">Q", data, at)[0])
            at += 8
        assert at == len(data) == classes[cls]["size"]
        return values

    name_of = {}
    for cls, name, _ in loads:
        name_of.setdefault(name, []).append(cls)
    nodes = [obj for obj, (cls, _) in instances.items() if cls in name_of["app/Node"]]
    assert len(nodes) == 2
    a, b = nodes
    assert refs(a) == [b] and refs(b) == [a]
    boxes = [obj for obj, (cls, _) in instances.items() if cls in name_of["app/Box"]]
    assert len(boxes) == 4
    pointed = {}
    for obj in boxes:
        left, right = refs(obj)
        pointed[obj] = (left, right)
    tops = [obj for obj, (left, right) in pointed.items() if left in pointed and right in pointed and left != right]
    assert len(tops) == 1
    top = tops[0]
    left, right = pointed[top]
    assert pointed[left][0] == pointed[right][0] != 0
    assert pointed[left][0] == pointed[right][0]
    assert {n for _, n, _ in loads} >= {
        "java/lang/ref/WeakReference",
        "java/lang/ref/SoftReference",
        "java/lang/ref/PhantomReference",
        "java/lang/ref/Finalizer",
    }
    for ref_name in (
        "java/lang/ref/WeakReference",
        "java/lang/ref/SoftReference",
        "java/lang/ref/PhantomReference",
        "java/lang/ref/Finalizer",
    ):
        holders = [obj for obj, (cls, _) in instances.items() if cls in name_of[ref_name]]
        expect = 2 if ref_name == "java/lang/ref/WeakReference" else 1
        assert len(holders) == expect and all(refs(holder)[0] != 0 for holder in holders)
    assert any(item[1] == "prim" and item[2] == [1, 2, 3] for item in arrays)
    node_ids = set(nodes)
    object_arrays = [item for item in arrays if item[1] != "prim"]
    assert len(object_arrays) == 1
    assert set(object_arrays[0][1]) == node_ids
    array_edges = {item[0]: item[1] for item in object_arrays}
    reference_names = {
        "java/lang/ref/Reference",
        "java/lang/ref/WeakReference",
        "java/lang/ref/SoftReference",
        "java/lang/ref/PhantomReference",
        "java/lang/ref/Finalizer",
    }

    def class_name(cls):
        return next(name for name, ids in name_of.items() if cls in ids)

    def is_reference(cls):
        while cls:
            if class_name(cls) in reference_names:
                return True
            cls = classes[cls]["super"]
        return False

    strong_edges = {}
    weak_edges = {}
    for obj in instances:
        strong, weak = [], []
        for (field, _), value in zip(layout(instances[obj][0]), refs(obj)):
            if value == 0:
                continue
            if is_reference(instances[obj][0]) and field == "referent":
                weak.append(value)
            else:
                strong.append(value)
        strong_edges[obj] = strong
        weak_edges[obj] = weak

    def reachable(follow_weak):
        seen = set()
        pending = list(rooted)
        while pending:
            obj = pending.pop()
            if obj == 0 or obj in seen:
                continue
            seen.add(obj)
            pending.extend(strong_edges.get(obj, ()))
            pending.extend(array_edges.get(obj, ()))
            if follow_weak:
                pending.extend(weak_edges.get(obj, ()))
        return seen

    strong = reachable(False)
    with_weak = reachable(True)
    for ref_name in (
        "java/lang/ref/WeakReference",
        "java/lang/ref/SoftReference",
        "java/lang/ref/PhantomReference",
        "java/lang/ref/Finalizer",
    ):
        for holder in (obj for obj, (cls, _) in instances.items() if cls in name_of[ref_name]):
            assert holder in strong
    weak_referents = [refs(obj)[0] for obj, (cls, _) in instances.items() if cls in name_of["java/lang/ref/WeakReference"]]
    assert any(referent in strong for referent in weak_referents)
    assert any(referent not in strong and referent in with_weak for referent in weak_referents)
    for ref_name in ("java/lang/ref/SoftReference", "java/lang/ref/PhantomReference", "java/lang/ref/Finalizer"):
        referent = refs(next(obj for obj, (cls, _) in instances.items() if cls in name_of[ref_name]))[0]
        assert referent not in strong and referent in with_weak
    widget_ids = [obj for obj, (cls, _) in instances.items() if cls in widgets]
    assert len(widget_ids) == 2 and all(obj in strong for obj in widget_ids)
    assert all(item[0] in strong for item in arrays)
    assert all(element in node_ids for element in object_arrays[0][1])
    loaders = {classes[cls]["loader"] for cls in widgets}
    assert 0 not in loaders and len(loaders) == 2
    assert len(blob) < 150_000


def main():
    dest = Path(sys.argv[1] if len(sys.argv) > 1 else "synthetic-heap.hprof")
    blob = build_dump()
    verify(blob)
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_bytes(blob)
    print(f"wrote {dest} ({len(blob)} bytes)")


def build_dump():
    dump = Dump()

    def s(text):
        return dump.string(text)

    def o(key):
        return dump.ident(("obj", key))

    name = {
        "object": s("java/lang/Object"),
        "loader": s("java/lang/ClassLoader"),
        "thread": s("java/lang/Thread"),
        "reference": s("java/lang/ref/Reference"),
        "weak": s("java/lang/ref/WeakReference"),
        "soft": s("java/lang/ref/SoftReference"),
        "phantom": s("java/lang/ref/PhantomReference"),
        "finalizer": s("java/lang/ref/Finalizer"),
        "node": s("app/Node"),
        "box": s("app/Box"),
        "widget": s("app/Widget"),
        "ints": s("[I"),
        "nodes": s("[Lapp/Node;"),
        "to": s("to"),
        "left": s("left"),
        "right": s("right"),
        "held": s("held"),
        "referent": s("referent"),
        "hub": s("app/Hub"),
    }
    cls = {key: o("class." + key) for key in (
        "object", "loader", "thread", "reference", "weak", "soft", "phantom", "finalizer",
        "node", "box", "widget1", "widget2", "ints", "nodes", "hub",
    )}
    loader1, loader2, thread = o("loader1"), o("loader2"), o("thread")
    node_a, node_b = o("nodeA"), o("nodeB")
    top, left, right, shared = o("top"), o("left"), o("right"), o("shared")
    widget1, widget2 = o("widget1"), o("widget2")
    weak, weak_only_holder = o("weak"), o("weakOnlyHolder")
    soft, phantom, finalizer = o("soft"), o("phantom"), o("finalizer")
    # node_a is also a JNI root, so it is reachable strongly and through weak.
    weak_only, soft_only, phantom_only, final_only = o("weakOnly"), o("softOnly"), o("phantomOnly"), o("finalOnly")
    ints, nodes, hub = o("ints"), o("nodes"), o("hub")
    hub_fields = [
        (s("diamond"), top),
        (s("first"), widget1),
        (s("second"), widget2),
        (s("counts"), ints),
        (s("elements"), nodes),
        (s("anchor"), node_a),
        (s("byWeak"), weak),
        (s("byWeakOnly"), weak_only_holder),
        (s("bySoft"), soft),
        (s("byPhantom"), phantom),
        (s("byFinal"), finalizer),
    ]

    subs = bytearray()
    empty = []
    referent = [(name["referent"], OBJECT)]
    subs += class_dump(cls["object"], 0, 0, 0, [], empty)
    subs += class_dump(cls["loader"], cls["object"], 0, 0, [], empty)
    subs += class_dump(cls["thread"], cls["object"], 0, 0, [], empty)
    subs += class_dump(cls["reference"], cls["object"], 0, 8, [], referent)
    for key in ("weak", "soft", "phantom", "finalizer"):
        subs += class_dump(cls[key], cls["reference"], 0, 8, [], empty)
    subs += class_dump(cls["node"], cls["object"], 0, 8, [(name["held"], OBJECT, u8(node_a))], [(name["to"], OBJECT)])
    subs += class_dump(
        cls["box"], cls["object"], 0, 16, [], [(name["left"], OBJECT), (name["right"], OBJECT)]
    )
    subs += class_dump(cls["widget1"], cls["object"], loader1, 0, [], empty)
    subs += class_dump(cls["widget2"], cls["object"], loader2, 0, [], empty)
    subs += class_dump(cls["ints"], cls["object"], 0, 0, [], empty)
    subs += class_dump(cls["nodes"], cls["object"], 0, 0, [], empty)
    subs += class_dump(cls["hub"], cls["object"], 0, 8 * len(hub_fields), [], [(field, OBJECT) for field, _ in hub_fields])
    subs += u1(ROOT_STICKY_CLASS) + u8(cls["node"])
    subs += u1(ROOT_JAVA_FRAME) + u8(hub) + u4(1) + u4(0)
    subs += u1(ROOT_JNI_GLOBAL) + u8(node_a) + u8(o("jniGlobalRef"))
    subs += u1(ROOT_JNI_LOCAL) + u8(widget1) + u4(1) + u4(1)
    subs += u1(ROOT_THREAD_OBJECT) + u8(thread) + u4(1) + u4(0)
    subs += instance(loader1, cls["loader"], b"")
    subs += instance(loader2, cls["loader"], b"")
    subs += instance(thread, cls["thread"], b"")
    subs += instance(node_a, cls["node"], u8(node_b))
    subs += instance(node_b, cls["node"], u8(node_a))
    subs += instance(top, cls["box"], u8(left) + u8(right))
    subs += instance(left, cls["box"], u8(shared) + u8(0))
    subs += instance(right, cls["box"], u8(shared) + u8(0))
    subs += instance(shared, cls["box"], u8(0) + u8(0))
    subs += instance(widget1, cls["widget1"], b"")
    subs += instance(widget2, cls["widget2"], b"")
    subs += instance(weak_only, cls["object"], b"")
    subs += instance(soft_only, cls["object"], b"")
    subs += instance(phantom_only, cls["object"], b"")
    subs += instance(final_only, cls["object"], b"")
    subs += instance(weak, cls["weak"], u8(node_a))
    subs += instance(weak_only_holder, cls["weak"], u8(weak_only))
    subs += instance(soft, cls["soft"], u8(soft_only))
    subs += instance(phantom, cls["phantom"], u8(phantom_only))
    subs += instance(finalizer, cls["finalizer"], u8(final_only))
    subs += instance(hub, cls["hub"], b"".join(u8(value) for _, value in hub_fields))
    subs += u1(PRIMITIVE_ARRAY) + u8(ints) + u4(0) + u4(3) + u1(INT) + u4(1) + u4(2) + u4(3)
    subs += u1(OBJECT_ARRAY) + u8(nodes) + u4(0) + u4(2) + u8(cls["nodes"]) + u8(node_a) + u8(node_b)

    body = b""
    for ident, text in dump.strings:
        body += record(STRING, u8(ident) + text.encode("utf-8"))
    loaded = [
        (cls["object"], name["object"]),
        (cls["loader"], name["loader"]),
        (cls["thread"], name["thread"]),
        (cls["reference"], name["reference"]),
        (cls["weak"], name["weak"]),
        (cls["soft"], name["soft"]),
        (cls["phantom"], name["phantom"]),
        (cls["finalizer"], name["finalizer"]),
        (cls["node"], name["node"]),
        (cls["box"], name["box"]),
        (cls["widget1"], name["widget"]),
        (cls["widget2"], name["widget"]),
        (cls["ints"], name["ints"]),
        (cls["nodes"], name["nodes"]),
        (cls["hub"], name["hub"]),
    ]
    for serial, (class_id, name_id) in enumerate(loaded, start=1):
        body += record(LOAD_CLASS, u4(serial) + u8(class_id) + u4(0) + u8(name_id))
    body += record(HEAP_SEGMENT, bytes(subs))
    body += record(HEAP_END, b"")
    return b"JAVA PROFILE 1.0.2\0" + u4(8) + u4(0) + u4(0) + body


if __name__ == "__main__":
    main()
