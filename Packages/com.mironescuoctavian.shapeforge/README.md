# ShapeForge package

Work in progress: this package will replace the ShapeForge app in `Assets/ShapeForge`.

It currently holds the Drape solver. The solver transfers a body blendshape to a garment made for the same avatar in two
stages:

1. **Match.** Each garment vertex that lies close to the body and faces the same way follows the body's movement,
   lightly blurred around its closest point. Vertices without a reliable match, such as cloth spanning a gap, are
   filled in smoothly from their matched neighbors.
2. **Settle.** The garment is solved as one surface. Bumps in the motion smaller than about a centimeter are smoothed
   out, and cloth that ends up inside the shaped body is held at its surface.

Until the app moves here, the existing window uses the solver when Transfer Method is set to Drape under Advanced.

Known limits: small rigid parts such as buttons move with the cloth but do not tilt with the surface under them.
