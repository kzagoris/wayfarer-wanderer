package example

import kotlin.test.Test
import kotlin.test.assertEquals

class PlatformTest {
    @Test
    fun counts() = assertEquals(commonSecret(), Counter().next())
}
