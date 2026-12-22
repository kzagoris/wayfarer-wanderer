package example

import kotlinx.atomicfu.atomic

/** What each of the three targets says for itself. */
expect fun platformName(): String

/** What the JVM says, and the two on JavaScript say together. */
expect class Host() {
    fun describe(): String
}

class Counter {
    private val count = atomic(0)
    fun next(): Int = count.incrementAndGet()
}

fun greeting(): String = "Hello from ${platformName()} on ${Host().describe()}"

internal fun commonSecret(): Int = 1
