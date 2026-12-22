package example

import kotlin.test.Test
import kotlin.test.assertEquals

class JvmTest {
    @Test
    fun named() = assertEquals("jvm", platformName())
}
