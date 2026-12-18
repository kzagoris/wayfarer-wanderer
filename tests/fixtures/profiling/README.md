# Profiling fixtures

Small `.jfr` recordings and one synthetic `.hprof` for the profiler tests. Each source recording is under 150 KB. `truncated-second-chunk.jfr` is one of those plus a cut of it, so it is a little larger. The heap dump is a few KB. Nothing here is a live HotSpot heap.

## JFR

Recorded with Temurin 21.0.13.1 (`jdk.jfr`, the `profile` configuration) and checked with `jdk.jfr.consumer.RecordingFile` on that same JDK 21. The `Category=JVM` fixture test reads them back through the tooling JDK. `SampleKt`'s method names (`compute$default`, `invokeSuspend`, `lambda$compute$0`, `compute$lambda$0`) are not legal Java identifiers, so that class is assembled as a class file; `RecordFixtures.java` loads it and also runs a real Java lambda. `compute$lambda$0` is a Kotlin 2 lambda (`name$lambda$n`).

```
python3 tests/fixtures/profiling/write_samplekt.py /tmp/profiling-build/SampleKt.class
javac -d /tmp/profiling-build tests/fixtures/profiling/RecordFixtures.java
java -cp /tmp/profiling-build \
  -XX:CompileCommand=dontinline,SampleKt::* \
  -XX:CompileCommand=dontinline,RecordFixtures::* \
  RecordFixtures tests/fixtures/profiling
```

| File | What a reader should find |
| --- | --- |
| `cpu-loop.jfr` | `jdk.ExecutionSample` from a short CPU spin |
| `allocations.jfr` | `jdk.ObjectAllocationSample` |
| `gc-pauses.jfr` | `jdk.GarbageCollection`, `jdk.GCPhasePause`, and `jdk.GCHeapSummary` |
| `contention.jfr` | `jdk.JavaMonitorEnter` and `jdk.ThreadPark` |
| `kotlin-names.jfr` | Execution samples whose stacks include `SampleKt.compute$default`, `SampleKt.invokeSuspend`, `SampleKt.lambda$compute$0`, `SampleKt.compute$lambda$0`, and the Java lambda on `runLambda` |
| `truncated-tail.jfr` | The first half of `cpu-loop.jfr`'s chunk. The prefix is `FLR\0` and the header's chunk size is the whole chunk, so the file ends mid-chunk. `RecordingFile` refuses it. |
| `truncated-second-chunk.jfr` | One complete chunk of `cpu-loop.jfr`, then the first half of that chunk again. `RecordingFile` reads the events in the complete chunk. |

## HPROF

```
python3 tests/fixtures/profiling/write_hprof.py tests/fixtures/profiling/synthetic-heap.hprof
```

`synthetic-heap.hprof` is `JAVA PROFILE 1.0.2`, big-endian, 8-byte ids, timestamp 0, one `0x1C` heap-dump segment and a `0x2C` end. Class dumps name their own fields.

- `app/Node`: A.`to` = B and B.`to` = A. Static `held` points at A. `ROOT_STICKY_CLASS` is the Node class.
- `app/Box`: a diamond. Top points at left and right, and both point at one shared node. `ROOT_JAVA_FRAME` is top.
- `int[]` is `{1, 2, 3}`. `[Lapp/Node;` holds the two nodes.
- `app/Hub` is the Java-frame root. It points at the diamond, both widgets, both arrays, node A, and every reference holder, so those are reachable without walking a weak referent.
- `ROOT_JNI_GLOBAL` is A, `ROOT_JNI_LOCAL` is one widget, `ROOT_THREAD_OBJECT` is a `java/lang/Thread`.
- `WeakReference`, `SoftReference`, `PhantomReference` and `Finalizer` each extend `java/lang/ref/Reference`. One `WeakReference` points at A, which a root also points at, so A is reachable strongly and weakly. A second `WeakReference` points at an object nothing else points at. The soft, phantom and finalizer referents are reachable only through those references.
- Two `LOAD_CLASS` records are named `app/Widget`, with different class ids and different class loaders.
