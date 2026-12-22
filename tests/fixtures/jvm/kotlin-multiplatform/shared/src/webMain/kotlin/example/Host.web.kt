package example

import kotlinx.browser.window

actual class Host actual constructor() {
    actual fun describe(): String = window.location.host
}

fun onlyWeb(): String = Host().describe()
