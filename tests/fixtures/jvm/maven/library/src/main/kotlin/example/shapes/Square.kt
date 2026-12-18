package example.shapes

open class Square(val side: Double) : Polygon() {
    override fun area(): Double = side * side

    override fun describe(): String = "a square of side $side"

    override fun describe(prefix: String): String {
        val text = describe()
        return prefix + text
    }
}

class RoundedSquare(side: Double) : Square(side) {
    override fun area(): Double = super.area() * 0.9

    fun corner(shape: Shape): String = shape.describe("corner of ")
}
