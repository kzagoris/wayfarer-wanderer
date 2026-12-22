package example

actual fun platformName(): String = onlyJs().toString()

fun onlyJs(): dynamic = js("'js'")
