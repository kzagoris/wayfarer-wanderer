package example

import org.junit.Assert.assertNotNull
import org.junit.Test

class PriceTest {
    @Test
    fun named() = assertNotNull(Price.name())
}
