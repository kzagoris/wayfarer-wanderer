package example

import org.apache.commons.io.FilenameUtils

actual fun platformName(): String = JavaSide.name()

actual class Host actual constructor() {
    actual fun describe(): String = FilenameUtils.getName("/hosts/jvm")
}

fun onlyJvm(): Thread = Thread.currentThread()
