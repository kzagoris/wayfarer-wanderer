# Swing designer: rows and columns by mouse

How IntelliJ's GUI Designer lets you build a grid layout with the mouse, read from its source, and what Wayfarer's
`.form` designer needs to work the same way. The mockup is `docs/mockups/swing-grid-editing.png` (HTML beside it).

Source read (2026-12-07): `JetBrains/intellij-community`, `plugins/ui-designer/src/com/intellij/uiDesigner/`, mainly
`radComponents/RadAbstractGridLayoutManager.java`, `designSurface/GridInsertLocation.java`,
`designSurface/GridSpanInsertProcessor.java`, `designSurface/GridCaptionPanel.java`, `designSurface/ResizeProcessor.java`,
`GridChangeUtil.java`, `FormEditingUtil.java`, `actions/{InsertBefore,InsertAfter,Split,Delete}Action.java`, and
`resources/messages/UIDesignerBundle.properties`.

## What IntelliJ does

IntelliJ has no "add column" button in the property sheet. You make columns with the mouse in five ways, and all of
them work for every grid-like layout: `RadGridLayoutManager` (GridLayoutManager), `RadGridBagLayoutManager` and
`RadFormLayoutManager` all extend `RadAbstractGridLayoutManager`. A GridBagLayout child in a `.form` keeps the same
`<grid row column row-span col-span>` constraints, plus `<gridbag weightx weighty>`.

### 1. Drop on a cell's edge: insert a row or column

`RadAbstractGridLayoutManager.getDropLocation(container, point)`:

1. Find the cell under the point from the grid's real cell coordinates and sizes (`getGridCellCoords` /
   `getGridCellSizes`). Cells are columns × rows, not component boxes.
2. `EPSILON = 4` px. Within 4 px of the cell's top edge the mode is `RowBefore`, within 4 px of its bottom `RowAfter`.
   Then, overriding that, within 4 px of its left edge it is `ColumnBefore` and within 4 px of its right `ColumnAfter`.
   In a corner the column wins.
3. `normalize()`: `RowBefore` row *n* > 0 becomes `RowAfter` row *n*−1 (and the same for columns), so the line
   between two cells is one place whichever side you come from.
4. Feedback (`GridInsertLocation.placeFeedback`): an 8 px bar (`w = 4` each side of the grid line) with arrowheads
   (`INSERT_ARROW_SIZE = 3`), drawn along the grid line and as long as the cells the dragged component would fill. A
   tooltip names the place: `panel1 (row 0, after col 0)`, `panel1 (col 1, before row 2)`. Rows and columns get the
   same kind of feedback and the same words.
5. Dropping after the last column, where the container has room, shows a rectangle the size of the component in the
   free space past the grid instead of a line. The same happens after the last row.
6. A drop that would cut through a component spanning the line is refused (`isInsertInsideComponent`).
7. `processDrop` inserts the row or column (`insertGridCells`), which shifts the components at or after it and widens
   the ones that span across it, then drops the component into the new cell.

### 2. Drop in the space beside a component: "span insert"

This happens when the point is inside a cell but not near its edge, and the cell's component doesn't fill it. Nothing
is inserted on the component itself. But if the point is in free space more than `INSERT_RECT_MIN_SIZE = 15` px past
the component's box (left, right, above or below), that is an insert there. Example: a JButton at the left of a wide
cell, with the pointer to its right, means `ColumnAfter`.

The feedback is a filled rectangle over that free space, not a line. On drop, `GridSpanInsertProcessor` inserts the
column (or row) and gives the other components in that row or column one more span. Everything else stays where it
was, and the new component appears where the space was. This only happens when another component shares the row or
column (`spanInsertMode`). Otherwise it is a plain insert.

### 3. Row and column headers (captions)

`GuiEditor` puts two `GridCaptionPanel`s on the design surface: a column strip along the top and a row strip down the
left side. They show the grid of the chosen container, or of the container holding the chosen component.

- Each row or column is a cell in the strip, sized like the real row or column. A **↔ / ↕ marker** shows the ones that
  can grow (`paintCaptionDecoration` → `drawGrowMarker`).
- **Click** chooses a row or column. Shift and Ctrl+click choose more. The canvas highlights what is chosen, and the
  property sheet shows the row's or column's properties (for FormLayout, its size spec).
- **Right-click** opens `getCaptionActions()`: *Insert row/column before this*, *Insert row/column after this*,
  *Split row/column*, *Delete row/column(s)*.
- **Delete** on the strip deletes the chosen rows or columns (`MyDeleteProvider`). It is refused when the grid would
  drop below its minimum (one).
- **Drag a header** to move rows or columns, with everything in them (`MyDnDSource` / `MyDnDTarget` →
  `processCellsMoved` → `GridChangeUtil.moveCells`).
- **Drag the line between two headers** to resize, where the layout allows it (`canResizeCells`). For
  GridLayoutManager this sets the preferred size of the components that sit in that row or column alone.

### 4. Insert, Split and Delete

- *Insert before/after* (`insertGridCells(container, index, isRow, isBefore, false)`): an empty row or column. The
  components at or after it shift, and the ones spanning across it widen.
- *Split* (`GridChangeUtil.splitCell`): insert **after**, then add one span to every component whose span **ends** in
  the split row or column. The form looks the same, and the grid has one more column, which you then fill with a span
  handle (5) or a drop (1). This is how you "split a column in two" by mouse.
- *Delete* (`FormEditingUtil.deleteRowOrColumn`): an empty row or column goes at once. One that holds components asks
  first ("delete N components?"), then deletes them and the row or column. Spans across it shrink.

### 5. Span by dragging the selection handles

`ResizeProcessor`: when the chosen component's parent is a grid, its eight handles snap to whole cells. Feedback is the
cell range, with a tooltip like `JTextField: 2 rows × 2 columns` (`resize.feedback`). On release it sets row, column,
row-span and col-span. A range that would overlap another component shows the no-drop cursor and is not applied
(`isGridSpanDropAllowed`).

### Also relevant, from the same designer

- *Surround With* (Ctrl+Alt+T) wraps the chosen components in a new JPanel with their grid kept. *Flatten* does the
  reverse. These are how nested layouts are made by mouse.
- *Expand / Shrink Selection* (Ctrl+W / Ctrl+Shift+W) climbs to the container, so you can choose a grid from a
  component and get its headers.
- *Show Grid* toggles the dashed cell lines of the chosen container.

## Where Wayfarer is today

**Step 1 is done (2026-12-07).** The previewer sends each GridLayoutManager panel's cells (`PreviewBox.Rows` and
`Columns`), `FormDropTargets.InGrid` follows IntelliJ's rule on them, span inserts widen the neighbours
(`FormPlace.Beside`, `FormTextEdits.SpreadOf`), and row and column lines are both 8 px bars with the words in a tag
beside them (`DropOverlay`). A span insert goes in at the component's span start or end (row or column), not the
hovered cell's, so beside a component spanning two columns it lands past both. Over a component's body the grid offers
nothing, and that no-drop is final: the search does not climb to an outer container.

**Step 2 is done (2026-12-07).** `FormGridCaptions` draws the column and row strips round the captioned grid's real
box, from the same bands as the drops (`FormDropTargets.BandsOf`). Click, Ctrl+click and Shift+click choose, the canvas
lights the chosen rows or columns, the right-click menu has IntelliJ's four actions, and Delete on a strip deletes
(refused at the last row or column; asking first where components would go with it). Grow markers follow Want Grow of
the components alone in a row or column (span 1; a spanning component counts for none, a simplification of IntelliJ's
`DimensionInfo`). The edits are `FormTextEdits.InsertCells`, `SplitCell` and `DeleteCells`. Not done from IntelliJ's
captions: the property sheet does not show a chosen row or column (GridLayoutManager rows have no properties of their
own; that matters for FormLayout), and line drags (step 6) are still to come (header drags are step 4, below).

**Step 3 is done (2026-12-07).** A chosen child of a GridLayoutManager grid has eight selection handles
(`Designer/DesignerHandles`, a layer over the canvas). Dragged, a handle's edges snap to whole cells of the same bands
(`FormDropTargets.SpanDragged`: a start edge goes to the row or column it is before the end of, an end edge to the last
one it is past the start of; at least one cell, never out of the grid; an axis the pointer has not moved along keeps
its span). The range is lit with IntelliJ's words
(`JTextField: 2 rows × 2 columns`), and on release `FormTextEdits.SetSpan` sets row, column, row-span and col-span in
one undo step. A range over another component lights nothing, shows the no-drop cursor, and is not applied. Not done
from IntelliJ: handles round components in other layouts (they would resize nothing in Wayfarer, so they are not
drawn), and the handles do not show the component's new size live while dragged (only the range is lit).

**Step 4 is done (2026-12-07).** A caption pressed and dragged along its strip moves the chosen rows or columns, with
everything in them, to the line between two captions nearest the pointer (`FormGridCaptions.GapAt`), an 8 px bar lit
there and named (`Move row 1 before row 0`, `Move rows 0, 1 after row 2`). A press on one of several chosen keeps them
all for the drag and chooses it alone when let go without one; Ctrl/Shift choosing, the menu and Delete are as in step
2. `FormTextEdits.MoveCells` renumbers the moved components and the passed-over ones in one undo step, the moved rows
or columns chosen after. Where IntelliJ's `moveCell` moves a spanning component by its start cell alone (which can
leave it straddling rows it no longer covers), Wayfarer refuses any move that would split a component's rows apart
(the gap cuts through it, or only some of its rows move), and a move that changes nothing; both show the no-drop
cursor and light nothing. So does a drag off the canvas (the pointer may leave the strip, not the canvas); a change of
the text mid-drag ends the drag.

**Step 5 is done (2026-12-07).** GridBagLayout panels are edited as grids, as IntelliJ's `RadGridBagLayoutManager`
(a `RadAbstractGridLayoutManager`) does: `FormTextEdits.IsGrid` takes GridLayoutManager and GridBagLayout alike, and
the drops, span inserts, captions with Insert/Split/Delete, span handles and caption moves all take a GridBag panel.
Only `<grid>`'s cell attributes change, so each child's `<gridbag>` (weights, insets, ipad) stays as written; a new child
gets `<gridbag weightx="0.0" weighty="0.0"/>`. GridBagLayout writes no row or column count, so its rows and columns are
as far as its children reach: an empty row inserted past the last child leaves nothing in the text (as in IntelliJ,
where GridBagLayout collapses it), and one between children is drawn 0 px high (its caption still 8 px). A drop near
such a collapsed row or column fills its empty cell instead of inserting another one (GridLayoutManager's empty rows
too). Grow markers come from the weights the layout gave each row or column (`getLayoutWeights`, sent with the cells,
so a spanning child's weight counts), else from the text (a span-1 child's `weightx` or `weighty` above 0), not size
policies. The previewer sends a GridBag panel's real cells (`FormRenderer.gridBagCells`, from `getLayoutOrigin`,
`getLayoutDimensions` and `getLayoutWeights`), and the
form compiler and previewer already read GridBag children from `<grid>` (`FormCompilerTest.borderFlowAndGridBagLayouts`).

The list below is how it stood before step 1. Its last three points are now done.


- `Forms/FormDropTargets.InGrid` already inserts rows **and** columns on a canvas drop (tested in
  `FormTextEditsTests` and the Login walkthrough). It decides from the hovered **component's** box (the nearest side by
  fraction), not from the cell's edges. That is hard to predict: most of a component's area gives a column, and only
  the exact middle gives a row.
- `FormDesignerView.Zoned` draws a column insert as a **6 px bar with no words** (`labelled: false`), while a row
  insert is the thick labelled "+ Drop X here (new row N)" bar. So column inserts are easy to miss.
- Tree drops (`TreeTargetAt` → `Beside`) and palette clicks only ever add a **new row** in a grid.
- No row or column headers. No Insert, Split or Delete for a row or column. No span handles. Deleting an emptied row
  or column is still open in `docs/todo.md`.
- GridBagLayout containers are handled as **ordered children** (`FormHolds.GridBag` → `FormPlace.At(container, -1)`),
  even though their children carry `<grid row column …>`. IntelliJ edits them as grids.

## What to build, in order

Each step can ship on its own and is testable headless, like the existing designer tests.

1. **Cell-edge drop rule and equal feedback** (done). Rewrite `FormDropTargets.InGrid` on IntelliJ's rule: find the cell from
   the row and column bands (already computed), use a 4 px band along each cell edge in design units (column checked
   last), and treat free space more than 15 px past a component inside its cell as span insert. Keep the empty-cell
   and empty-panel cases. Draw column lines like row lines (same thickness, arrowheads) and label both with the
   IntelliJ words: `panel1 (row 0, after col 0)`. New `FormPlaceKind`, or a flag on `NewRow`/`NewColumn`, for span
   insert. `FormTextEdits.Insert` then gives the neighbours one more span instead of shifting.
2. **Row and column headers** (done). Two strips on the canvas round the chosen grid's real box, laid out from the same bands.
   Click and Shift/Ctrl+click choose, the canvas highlights, and a right-click menu offers *Insert before*, *Insert
   after*, *Split* and *Delete* (row or column wording by strip). Delete key on a strip. Grow markers from
   `hsize-policy`/`vsize-policy` (Want Grow). New pure edits in `FormTextEdits`: `InsertCells`, `SplitCell`,
   `DeleteCells` (asks first when it holds components, through the view, like `FieldAsked`), each one undo step.
3. **Span handles** (done). Handles on the chosen grid child that snap to cells, with a refused cursor on overlap. Edit via
   `SetGrid` (row, column, row-span, col-span) in one step.
4. **Move rows and columns by dragging headers** (done). `FormTextEdits.MoveCells`, renumbering the moved and passed-over
   components.
5. **GridBagLayout as a grid** (done). `FormHolds.GridBag` uses the grid paths (cells, inserts, headers, spans), keeping the
   `<gridbag>` weights. Check that `jvm/form-compiler` and `jvm/form-previewer` already read GridBag from the `<grid>`
   constraints (the fixture `gridbag/GridBagForm.form` suggests so).
6. Later: *Surround With JPanel* / *Flatten*, *Expand Selection* to the container, and header line drags to resize.

Tests for each step follow `FormDesignerTests` and `FormTextEditsTests`: a real pointer drag, the text after, and one
Undo back.
