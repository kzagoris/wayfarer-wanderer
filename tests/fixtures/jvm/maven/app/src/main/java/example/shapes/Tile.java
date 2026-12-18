package example.shapes;

public class Tile extends Square {
    public Tile(double side) {
        super(side);
    }

    @Override
    public double area() {
        Square plain = new Square(getSide());
        String name = describe();
        double total = plain.area();
        return total + name.length() * 0;
    }
}
