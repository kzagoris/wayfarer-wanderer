package example.shapes;

public abstract class Polygon implements Shape {
    @Override
    public String describe() {
        return "a polygon of area " + area();
    }

    @Override
    public String describe(String prefix) {
        return prefix + describe();
    }
}
