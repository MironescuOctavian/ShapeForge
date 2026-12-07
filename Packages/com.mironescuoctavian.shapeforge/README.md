# ShapeForge package

Work in progress: this package will replace the ShapeForge app in `Assets/ShapeForge`.

It currently holds two solvers that transfer a body blendshape to a garment made for the same avatar.

**Wrap** (the default) moves the garment with a smooth motion field around the body:

1. **Field.** Each garment vertex takes the area-weighted Gaussian average of the body's motion around it in 3D, about
   6 mm wide for cloth on the skin and wider by 0.6 mm per millimeter of gap. Tight cloth follows the body closely and
   loose cloth follows its overall shape.
2. **Cohere.** The motion is averaged over garment vertices within a few millimeters, whatever piece or layer they belong
   to, so layers, seams and small parts lying together move together.
3. **Contact.** Cloth that would end up inside the shaped body is pushed out to its surface, and the push is smoothed
   into the cloth around it.

**Drape** works in two stages:

1. **Match.** Each garment vertex that lies close to the body and faces the same way follows the body's movement,
   lightly blurred around its closest point. Vertices without a reliable match, such as cloth spanning a gap, are
   filled in smoothly from their matched neighbors.
2. **Settle.** The garment is solved as one surface. Bumps in the motion smaller than about a centimeter are smoothed
   out, and cloth that ends up inside the shaped body is held at its surface.

Until the app moves here, the existing window uses these solvers through Transfer Method under Advanced.

Known limits: Wrap does not make loose cloth hang. A loose front panel below a shrinking bust keeps its place instead of
swinging back with the bust; creators handle this differently from one garment to the next, so it is left to editing.
Small rigid parts such as buttons move with the cloth but do not tilt with the surface under them.
