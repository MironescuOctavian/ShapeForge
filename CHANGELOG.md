# Changelog

## Unreleased

### Transfer
- **Wrap solver (default).** Moves the garment with a smooth motion field around the body: each vertex takes the
  Gaussian average of the body's motion around it, narrow on the skin and wider with the gap, then the motion is
  averaged over nearby garment vertices and cloth inside the shaped body is pushed out. Against creator-sculpted
  shapes on six Milltina outfits it matched the authored motion far more closely than Drape, without lumps or flaps,
  and runs about four times faster. Saved windows switch to Wrap once.
- **Wrap Smooth and Wrap Stiff.** Wrap with an extra smoothing pass over 20 mm or 40 mm of the garment, so hems,
  bands, belts and harnesses keep their shape where the skin under them slides unevenly, as under a shrinking bust.
- **Fabric no longer tears tight edges.** Where neighboring cloth points would be sent far apart, as across the crease
  under the bust, Fabric fills them in from the cloth around them. The Midnight Dominion leotard's underbust edge
  stays straight instead of breaking into steps (99th-percentile edge stretch 1.56 to 0.22), and accuracy against
  creator shapes is unchanged on average (59.6% to 59.5%): loose tops gain slightly, the jacket and shirt lose a few
  points. Tight edges now sit lower under the bust than with Wrap.
- **Scaled outfit prefabs land on the body.** Outfits are now placed on the body through the bones they are
  skinned to instead of their object transform. Many outfit prefabs scale the outfit object (for example to 1.5) and
  let the bones put the mesh back in place; these were read 200 to 530 mm away from the body, so their shapes came out
  wrong or empty. The preview, the brush and symmetry use the same mapping. Unscaled outfits are unchanged.
- **Fabric keeps layers together.** Cloth lying on other cloth, such as overlapping front panels, pocket flaps and
  buttons, now moves with it, and points at the same place that are not welded, such as the lips of a pocket slit,
  stay joined. The Milltina jacket no longer opens a see-through gap at its hip pockets (up to 21 mm before), and
  splits close on the hoodie and shirt as well. Accuracy against creator shapes rises slightly on average (59.5% to
  59.9% on Breasts_Small, 60.0% to 60.5% on Breasts_Cow).
- **Method per piece.** Each outfit piece in the window has its own method menu with a description of each method.
  The menu lists the Wrap methods from closest to the skin to stiffest, then Fabric for loose clothing. Each method
  is described in plain terms with outfit examples. Advanced sets the default for pieces that do not choose their
  own, and pieces that follow it show their method in italics.

### Window
- **Automatic methods.** Each piece starts on the method that suits it. Belts, harnesses, chokers, chains and rings
  start on Wrap Stiff, recognised by name (in English and Japanese) or by shape: thin bands within 12 mm of an edge
  and small solid parts. Bras, bikinis, bands and straps start on Wrap Smooth by name. The picks show in italics with
  the reason on hover, and choosing another method overrides them.
- **Piece list.** The list grows with the window instead of scrolling after six rows. Pieces the shape does not reach
  are folded into a "Not affected by this shape" group. Each piece shows Ready, Generated, Check fit or Failed instead
  of "Compatible", with details on hover.
- **Edit Fit.** The Edit button is now Edit Fit, and its hint says what it opens.
- **Body detection.** With no outfit chosen, the body comes from the enabled avatar, or the selected one when several
  are enabled. Preview copies made by NDMF and Modular Avatar no longer hide the body, and outfits on a disabled avatar
  find its body too.
- **Fixes.** The hint box no longer shows hints from other Unity windows, and an empty message bar no longer appears
  after scripts reload.
- **Fewer methods.** Drape and the classic Barycentric, Weighted and RBF transfers are no longer offered. Against
  shapes the outfit creators made themselves they scored well below Wrap and Fabric (the hoodie moved the wrong way
  with Drape), and saved choices of them switch to Wrap. The Drape solver stays in the package for comparison.

## 0.9.0

First public release.

### Transfer
- **Fabric solver (default).** Smooths body motion by the cloth's distance from the surface, lets loose fabric hang, carries unsupported straight sections by their end points, keeps small closed parts rigid, solves each garment as one surface and pushes cloth back outside the body.
- Classic Barycentric, Weighted and RBF transfers are available under Advanced.
- Preserves authored positive blendshape frames.
- Fits layered garments together and checks for cloth and body intersections.
- Generic body detection, with manual selection available.

### Editing
- Scene View editor with weight preview, cloth selection and isolation.
- Sculpt, smoothing, clipping, restore and relax brushes, vertex control, span straightening, protection masks and correction history.

### Output
- Saves separate mesh assets that keep skinning and existing blendshapes. Generated shapes can be removed.
- Optional Modular Avatar slider synchronization.

### Quality checks
- Automated checks for transfer accuracy, fit quality, the clipping workflow and Scene View editing.
- Development tools that score generated shapes against reference shapes and export per-vertex data.
