package example

actual fun platformName(): String = onlyWasm().toString()

fun onlyWasm(): JsString = "wasm".toJsString()
