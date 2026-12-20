<div align="center">

<img src="docs/images/banner.svg" alt="ShapeForge: precision blendshape transfer for Unity" width="100%">

<br>

[![Release 0.10.1](docs/images/badges/release.svg)](https://github.com/MironescuOctavian/ShapeForge/releases/latest)
![Unity 2022.3 and Unity 6](docs/images/badges/unity.svg)
[![MIT license](docs/images/badges/license.svg)](LICENSE)

[Installation](#installation) · [Usage](#usage) · [How it works](#how-it-works) · [Limitations](#limitations)

</div>

---

ShapeForge is a Unity Editor tool that transfers blendshapes from a character's body mesh to the clothing meshes made for that character. When the body changes shape, the clothing follows it.

Done by hand, this means sculpting every garment separately in a 3D modeling package. ShapeForge generates the shape inside Unity, lets you inspect and correct it in the Scene View, and saves the result as a new mesh asset. Source meshes are never modified.

## Features

| | Feature | Description |
|:---:|---|---|
| <img src="docs/images/icons/fabric.svg" width="20" height="20" alt=""> | **Fabric&nbsp;transfer** | Moves the garment like cloth: tight parts follow the skin, loose parts hang, hems stay smooth, and layers, buttons and pockets stay together. |
| <img src="docs/images/icons/layers.svg" width="20" height="20" alt=""> | **Layered&nbsp;clothing** | Fits several garments together and checks for cloth-to-cloth and cloth-to-body intersections. |
| <img src="docs/images/icons/frames.svg" width="20" height="20" alt=""> | **Multi&#8209;frame&nbsp;shapes** | Preserves the positive in-between frames of the source blendshape. |
| <img src="docs/images/icons/editor.svg" width="20" height="20" alt=""> | **Scene&nbsp;View&nbsp;editor** | Previews the fit at any weight with the avatar's other blendshapes as you set them, with brushes, vertex editing, one-step clipping fixes and undo. |
| <img src="docs/images/icons/heatmap.svg" width="20" height="20" alt=""> | **Fit&nbsp;heatmap** | Colors the cloth where the shape fits badly: clipping, stretched cloth and cloth that floats off the body. |
| <img src="docs/images/icons/auto.svg" width="20" height="20" alt=""> | **Automatic&nbsp;setup** | Finds the body of the enabled avatar and picks a transfer method for each piece from its name and shape. |
| <img src="docs/images/icons/safe.svg" width="20" height="20" alt=""> | **Non&#8209;destructive** | Saves separate mesh assets that keep skinning and existing blendshapes. Generated shapes can be removed. |
| <img src="docs/images/icons/link.svg" width="20" height="20" alt=""> | **Modular&nbsp;Avatar** | Optionally links garment sliders to the body. Modular Avatar is not required. |
| | **English&nbsp;and&nbsp;日本語** | The window and Edit Fit are available in English and Japanese. The language follows the system language and can be changed in the header. |

## Installation

1. Download the `.unitypackage` file from [Releases](https://github.com/MironescuOctavian/ShapeForge/releases).
2. In Unity, choose **Assets → Import Package → Custom Package** and import everything in it. The package contains the tool in `Assets/ShapeForge` and the solver it needs in `Packages/com.mironescuoctavian.shapeforge`.
3. Open **Tools → ShapeForge → Blendshape Generator**.

To update, import the new package over the old one. Generated meshes and saved hand edits in `Assets/ShapeForge/Generated` are kept, and newer versions keep reading them. To build the package from source, see the [installation and release guide](docs/INSTALLATION.md).

## Usage

The window walks through four numbered steps, each with a line that says what it found or what it still needs. The version is shown in the header, next to the language menu (English or 日本語).

1. **Avatar body.** Select the **Body Mesh**. With no outfit chosen, the body is taken from the enabled avatar.
2. **Outfit.** Select a single garment or the parent of several.
3. **Shapes.** Pick the **Source Shape**. Use **+ Add shape** to generate several shapes in one run.
4. **Pieces.** Check the garments to include, then click **Edit Fit** to review the fit at weights **0**, **50** and **100** (optional), or **Generate**. A progress bar shows each shape and garment, and **Cancel** stops before anything is changed.

**Edit after generating.** Garments that already have a shape ShapeForge generated can be checked too. **Edit Fit** opens them with the saved shape, and **Save Corrections** replaces it with the edited one. Shapes made by the garment's creator stay read-only.

**Controls.** In Edit Fit, the **Controls** box under the tool settings lists the mouse and keys for the current tool, and the line under it explains whatever the mouse is over.

**Hand edits are kept.** Corrections saved from Edit Fit are stored with the garment's original mesh. If you restore the shape and generate it again, for example with another method, Generate and Edit Fit put your edits back on top of the new fit. Uncheck **Keep saved hand edits** to start from the automatic fit instead.

<img src="docs/images/edit-fit.svg" alt="Edit Fit in the Scene View: the tool strip beside a garment shown as vertex dots and mesh lines, with a brush ring mirrored on the other side" width="100%">

**The heatmap** shows where a shape fits badly, measured against the garment as its creator made it:

<img src="docs/images/heatmap.svg" alt="Heatmap colors: red where skin pokes through, orange where cloth is stretched or squashed, blue where cloth floats off the body" width="100%">

<details>
<summary><b>Editor controls</b></summary>
<br>

- The Scene View shows **ShapeForge Edit Mode** while editing. Editing starts on **All Cloth**. To work on one garment, pick it from the cloth list or use **Select Cloth**.
- **Back** and **Resume Edit** switch views without discarding the draft.
- The tools sit in a strip on the left of the Scene View and in the ShapeForge window. A line at the bottom of the view says what the current tool does.

| Tool | What it does |
|---|---|
| **Select** | Click a garment to work on only that one, or the body for all of them. |
| **Vertices** (<kbd>B</kbd>) | Click, box or paint to select points. <kbd>Shift</kbd> adds and <kbd>Ctrl</kbd> removes. Double-click an edge for the whole hem. Drag an arrow or an orange dot to move the selection; **Soft spread** takes the cloth around it along. |
| **Grab** | Pull the cloth like clay. |
| **Push** | Paint the cloth outward, or inward with <kbd>Ctrl</kbd>. |
| **Smooth** | Even out bumps and wavy edges. |
| **Fix Clipping** | **Fix All** lifts the cloth out of the body in one step. Paint over any red dots that are left. |
| **Erase Edits** | Paint your edits away, back to the generated shape. |
| **More** | **Straighten** a strap between two points, **Relax** stretched cloth, **Scale Motion**, and **Lock** cloth in place. |

- **Heatmap** colors the cloth where the blendshape fits badly: red where skin pokes through, orange where the cloth is stretched or squashed, and blue where it floats off the body. It compares with the garment as its creator made it and updates while you edit.
- **Brush size:** press <kbd>F</kbd> and move the mouse, or <kbd>Shift</kbd> + scroll. Holding <kbd>Shift</kbd> while painting smooths.
- **Mirror** applies brush strokes to both sides of the body. **X-ray** shows points through the cloth.
- <kbd>Ctrl</kbd>+<kbd>Z</kbd> undoes and <kbd>Ctrl</kbd>+<kbd>Y</kbd> redoes. <kbd>Esc</kbd> cancels a stroke or clears the selection.
- **End Edit** closes a draft with no pending changes. Otherwise, choose **Save Corrections** or **Discard**.

</details>

## Troubleshooting

| Problem | What to do |
|---|---|
| Unity reports missing `ShapeForge.Drape` types after import. | The solver folder did not arrive. Copy `Packages/com.mironescuoctavian.shapeforge` from this repository into your project's `Packages` folder. |
| The window shows no garments, or the wrong body. | Choose the avatar's body under **Body Mesh**. Body and garments must be on the same avatar in the same scene. |
| A garment is listed under **Not affected by this shape**. | The shape does not move the part of the body under it, so it needs no shape. |
| *The outfit already has this blendshape.* | The creator already made this shape for the garment. ShapeForge does not replace it. |
| *The outfit already uses a generated mesh.* | Click **Restore** on the piece to remove the generated shape, then generate again. Hand edits are kept. |
| *Both meshes must be saved project assets.* | The mesh exists only in the scene, as some tools leave it. Save it as an asset or use the original model. |
| Garments stayed hidden or sliders changed after Unity closed during Edit Fit. | Open the project again. ShapeForge shows the garments and restores the sliders on the next start. |
| Cloth pokes through in some poses. | Open **Edit Fit**, use **Fix Clipping**, and check the shape at weights 50 and 100. |

## How it works

<img src="docs/images/pipeline.svg" alt="Fabric transfer in four steps: read the body, let fabric hang, solve as one piece, keep it outside the body" width="100%">

The Fabric solver, the default, treats each garment as one connected piece of cloth:

- **Body motion with distance.** Each cloth point takes the body's motion under it, blurred more the further the cloth stands off the skin, and counts it less the further away it is. Loose cloth that the body rises under hangs instead of rising fully.
- **One cloth solve.** A single smooth solve over the whole garment spreads that motion through the fabric, so cloth across a crease cannot fold into a flap. Targets that would tear an edge apart count less, open edges such as hems and strap edges keep a smooth line, and cloth lying on other cloth, such as overlapping panels, buttons and pocket slits, moves with it.
- **Contact.** Cloth that would end up inside the shaped body is pushed out, snug cloth that would be left floating is drawn back to the skin, and the cloth is solved again.

The Wrap solvers move each garment with a smooth motion field around the body instead: each vertex takes the Gaussian average of the body's motion around it, narrow on the skin and wider with the gap.

Each outfit piece has its own method menu in the piece list, grouped by use, with a description on hover:

| Method | Use it for |
|---|---|
| **Fabric** | Most clothes: tops, bodysuits, leotards, bras, straps, hoodies and jackets. Recommended and the default. |
| **Wrap** | Pieces that stay too loose with Fabric, such as fitted jackets and sweaters whose creators made them cling to the body. |
| **Wrap&nbsp;Smooth** | Bra bands, necklines and straps that still look wavy or bent. |
| **Wrap&nbsp;Stiff** | Belts, harnesses, chokers, O-rings, buckles and other hard parts that should not bend. |

Pieces start on the method that suits them. Belts, harnesses, chokers, chains and rings start on **Wrap Stiff**, recognised by name, and so do small solid parts. Bras, bikinis, bands and straps start on **Fabric**, recognised by name. These picks show in italics, with the reason on hover, and choosing another method overrides them. Other pieces use the default method set under **Advanced**.

Every method was scored against shapes that outfit creators made themselves, on 16 garments from 8 outfits. Fabric matched them most closely on average (72% against 68% for Wrap) and bends edges and stretches straps the least. Drape and the classic Barycentric, Weighted and RBF transfers scored well below these four and are no longer offered; saved choices of them switch to Fabric.

## Compatibility

| Component | Details |
|---|---|
| **Unity** | Unity 2022.3 and Unity 6. Developed on 6000.0.67f1; checks also pass on 2022.3.22f1, the version VRChat uses. Editor only. |
| **VRChat&nbsp;Avatars&nbsp;SDK** | Optional. Not needed to generate or edit shapes. |
| **Modular&nbsp;Avatar** | Optional. When installed, ShapeForge can link garment sliders to the body. |

## Limitations

- Clothing must be made for the same character model. ShapeForge does not refit clothing between different models.
- The solver was tuned and scored on one avatar, Milltina, mostly on bust shapes. It does not depend on the avatar, but other avatars and shapes such as hips and thighs have not yet been scored against creator-made shapes.
- Tightly fitted areas, thin straps and stacked layers can still intersect. The clipping check flags likely problems but cannot cover every animation pose.
- Source blendshapes with negative frame weights are not supported.
- Layered clothing and multi-frame shapes take longer to generate. In tests, one garment of 53,000 vertices took about 10 seconds and a layered outfit of eight 12,000-vertex garments about 16 seconds, per frame of the shape.

## Development

The editor tool is written in C# and lives in [`Assets/ShapeForge`](Assets/ShapeForge). Automated checks and test tools are in [`Validation`](Validation). Solver changes are tested against blendshapes that clothing creators sculpted by hand. See the [changelog](CHANGELOG.md) for the release history.

**Reporting an issue:** include your Unity version, package versions, blendshape weights, the transfer method and, if you are permitted to share one, a reproduction.

---

<div align="center">

Released under the [MIT license](LICENSE).

</div>
