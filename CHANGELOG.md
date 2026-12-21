# Changelog

## Unreleased

### Generator
- **Clearer window.** Each step sits in its own box, done steps use the ShapeForge amber instead of green, and the
  version is shown beside the title instead of above the language menu.
- **Shape tabs in Pieces.** With several shapes, tabs above the piece list pick the shape the list, Edit Fit and
  Restore show. They replace the Show buttons in step 3, which now lists the chosen shapes with a remove button each.

## 0.12.0

### Generator
- **Several shapes at once.** **+ Add shape** adds more body shapes to one run. Generate makes each chosen shape on
  every checked piece that needs it, in one undo step, and reports the result per shape.
- **Numbered steps.** The window is split into four steps (body, outfit, shapes, pieces), each with a status line that
  says what it found or what is missing. The version is shown in the header.
- **Japanese.** The window, Edit Fit, method descriptions, progress and messages are available in Japanese. The
  language starts from the system language and can be changed in the header.

### Edit Fit
- **Edit after generating.** Pieces with a shape that ShapeForge generated can be checked and opened in Edit Fit. They
  open with the saved shape, and Save Corrections replaces it with the edited version in one undo step. Shapes made by
  the garment's creator stay read-only.
- **Whole-ball Grab.** Grab now takes every point inside the brush, like EreMorph's sculpt: the back side, folds and
  separate parts of the piece move together instead of tearing away. **Whole ball** in the Grab settings turns it off
  to grab only the connected cloth facing the camera.
- **Controls box.** Under the tool settings, a box lists the mouse and keys for the current tool, and a line below it
  shows the help text of whatever the mouse is over.

## 0.11.0

### Edit Fit
- **Hand edits are kept.** Corrections saved from Edit Fit are stored as offsets from the automatic fit, per original
  mesh and shape, in `Generated/Edits`. Restoring a shape keeps them, and Generate and Edit Fit put them back on top
  of the new fit, so a shape can be generated again with another method without losing the work. **Keep saved hand
  edits** in the window turns this off for one run.
- **Garment sliders are safe during Edit Fit.** Garments that already have the edited shape follow the preview
  slider. Their weights are now put back before every scene save, and after Unity closes during an edit they are
  restored on the next start.

### Generator
- **Progress and Cancel.** Generate and Edit Fit show each garment and frame as they are fitted, and Cancel stops
  before anything is changed.

### Project
- **Unity 2022.3 support.** ShapeForge now also runs on Unity 2022.3, the version VRChat uses. There, Ctrl+Z and
  Ctrl+Y undo cloth edits while the Scene View or the ShapeForge window has focus.
- **Stable formats.** Generated meshes and saved hand edits carry a format version, and the transfer method numbers
  stored in window settings are fixed, so later versions keep reading projects made with this one.
- Troubleshooting section in the README for common install and setup problems.

## 0.10.1

### Edit Fit
- **The preview keeps the avatar's other shapes.** Edit Fit set every other blendshape on the body to 0, so editing
  one shape, like BottomHeavy, showed the breasts at full size under tops that were set to a smaller size. The body
  now keeps the weights it has in the scene, and only the shape being edited follows the preview slider.

## 0.10.0

### Transfer
- **Wrap solver.** Moves the garment with a smooth motion field around the body: each vertex takes the
  Gaussian average of the body's motion around it, narrow on the skin and wider with the gap, then the motion is
  averaged over nearby garment vertices and cloth inside the shaped body is pushed out. Against creator-sculpted
  shapes on six Milltina outfits it matched the authored motion far more closely than Drape, without lumps or flaps,
  and runs about four times faster.
- **Wrap Smooth and Wrap Stiff.** Wrap with an extra smoothing pass over 20 mm or 40 mm of the garment, so hems,
  bands, belts and harnesses keep their shape where the skin under them slides unevenly, as under a shrinking bust.
- **Fabric no longer tears tight edges.** Where neighboring cloth points would be sent far apart, as across the crease
  under the bust, Fabric fills them in from the cloth around them. The Midnight Dominion leotard's underbust edge
  stays straight instead of breaking into steps (99th-percentile edge stretch 1.56 to 0.22), and accuracy against
  creator shapes is unchanged on average (59.6% to 59.5%): loose tops gain slightly, the jacket and shirt lose a few
  points. Tight edges now sit lower under the bust than with Wrap.
- **Fabric is the default.** Against creator-made shapes on 16 garments from 8 outfits, Fabric matches 71.8% on
  average against 67.8% for Wrap, with less edge stretch, and 66.7% against 66.4% on Breasts_Cow. Saved
  windows switch to Fabric once. Wrap stays in the menu for pieces whose creators made them cling to the body.
- **Smooth hems.** Fabric keeps open edges, such as hems and the edges of bras and straps, on a smooth line. Edge
  waviness on the Midnight Dominion bikini drops from 2.1 to 1.1 mm and on the chest belt from 0.8 to 0.4 mm, for
  0.2 points of accuracy.
- **Snug cloth stays on the skin.** Fabric draws cloth that rested on the skin back when the shape would leave it
  standing off, like a bikini's side strap beside a shrinking bust. On the Midnight Dominion bikini, the share of
  moving points that lift more than 2 mm off the skin drops from 9% to under 1%. Accuracy over the 16 garments goes
  from 71.8% to 72.0%; edges stretch slightly more, and the Sweater Suit's hems are wavier (1.7 to 2.5 mm).
- **Small parts keep their shape between layers.** Keeping garments apart no longer bends narrow parts such as the
  strap loops around a belt's rings. It mistook a face met sideways past the loop's edge for a crossing and moved the
  loops on the Midnight Dominion chest belt by up to 8 mm.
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
  The menu lists Fabric first, for most clothes, then the Wrap methods from closest to the skin to stiffest. Each method
  is described in plain terms with outfit examples. Advanced sets the default for pieces that do not choose their
  own, and pieces that follow it show their method in italics.

### Window
- **Automatic methods.** Each piece starts on the method that suits it. Belts, harnesses, chokers, chains and rings
  start on Wrap Stiff, recognised by name (in English and Japanese), and so do small solid parts. Bras, bikinis, bands
  and straps start on Fabric by name (an ID strap matched its creator's shape 81.8% with Fabric, 67.8% with Wrap
  Smooth). Thin pieces are not sent to Wrap Stiff by shape: decorations lying on the skin follow it like cloth (a body
  ornament matched 73.1% with Fabric, 22.6% with Wrap Stiff). The picks show in italics with the reason on hover, and
  choosing another method overrides them.
- **Piece list.** The list grows with the window instead of scrolling after six rows. Pieces the shape does not reach
  are folded into a "Not affected by this shape" group. Each piece shows Ready, Generated, Check fit or Failed instead
  of "Compatible", with details on hover.
- **Edit Fit.** The Edit button is now Edit Fit, and its hint says what it opens.
- **Simpler editing tools.** Edit Fit has one list of tools, in a strip in the Scene View and in the window: Select,
  Vertices, Grab, Push, Smooth, Fix Clipping and Erase Edits, with the rarely used ones under More. A line at the
  bottom of the view says what the current tool does.
- **Brush circle.** The brush is drawn as a ring lying on the cloth, with a second ring on the mirrored side. Press F to
  resize it, hold Shift to smooth and Ctrl to reverse. Push and Smooth now paint along the stroke.
- **Vertex editing.** Vertices show as round dots with the mesh lines between them, orange when selected. Select by
  click, box or painting, or double-click an edge for the whole hem, then drag the arrows. Soft spread moves the
  cloth around the selection with it.
- **Fix All.** Lifts the cloth out of the body in one step, and one undo reverses it. Touching layers and contact too
  shallow to see are no longer reported as left over.
- **Heatmap.** Colors the cloth where the blendshape fits badly: red for clipping, orange for stretched or squashed
  cloth, blue for cloth that floats off the body. It is measured against the garment as its creator made it and against
  how the skin under it moved, so cloth that shrinks with the body or always hung loose is not marked.
- **Undo while editing.** Ctrl+Z and Ctrl+Y always act on the cloth edits during a session. Before, they could reach
  Unity's own undo and change the scene when nothing in the Scene View had keyboard focus. After editing, Ctrl+Z no
  longer hides the garments.
- **Crash recovery.** Garments hidden for the preview show again on the next start if Unity closes while editing.
- **Body detection.** With no outfit chosen, the body comes from the enabled avatar, or the selected one when several
  are enabled. Preview copies made by NDMF and Modular Avatar no longer hide the body, and outfits on a disabled avatar
  find its body too.
- **Fixes.** The hint box no longer shows hints from other Unity windows, and an empty message bar no longer appears
  after scripts reload.
- **Fewer methods.** Drape and the classic Barycentric, Weighted and RBF transfers are no longer offered. Against
  shapes the outfit creators made themselves they scored well below Wrap and Fabric (the hoodie moved the wrong way
  with Drape), and saved choices of them switch to Fabric. The Drape solver stays in the package for comparison.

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
