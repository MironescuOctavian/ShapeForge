<div align="center">

<img src="docs/images/banner.svg" alt="ShapeForge: precision blendshape transfer for Unity" width="100%">

<br>

![Unity 6](docs/images/badges/unity.svg)
[![MIT license](docs/images/badges/license.svg)](LICENSE)

[Installation](#installation) · [Usage](#usage) · [How it works](#how-it-works) · [Limitations](#limitations)

</div>

---

ShapeForge is a Unity Editor tool that transfers blendshapes from a character's body mesh to the clothing meshes made for that character. When the body changes shape, the clothing follows it.

Done by hand, this means sculpting every garment separately in a 3D modeling package. ShapeForge generates the shape inside Unity, lets you inspect and correct it in the Scene View, and saves the result as a new mesh asset. Source meshes are never modified.

## Features

| Feature | Description |
|---|---|
| **Wrap transfer** | Moves the garment with a smooth motion field around the body: tight cloth follows the skin, loose cloth follows the overall shape. |
| **Layered clothing** | Fits several garments together and checks for cloth-to-cloth and cloth-to-body intersections. |
| **Multi-frame shapes** | Preserves the positive in-between frames of the source blendshape. |
| **Scene View editor** | Previews the fit at any weight, with sculpting, smoothing, vertex editing, span straightening and undo. |
| **Non-destructive output** | Saves separate mesh assets that keep skinning and existing blendshapes. Generated shapes can be removed. |
| **Modular Avatar support** | Optionally links garment sliders to the body. Modular Avatar is not required. |

## Installation

1. Download the `.unitypackage` file from [Releases](https://github.com/MironescuOctavian/ShapeForge/releases).
2. In Unity, choose **Assets → Import Package → Custom Package** and import the file.
3. Open **Tools → ShapeForge → Blendshape Generator**.

To build the package from source, see the [installation and release guide](docs/INSTALLATION.md).

## Usage

1. Select the **Body Mesh**, the **Outfit** and the **Source Shape**. The outfit can be a single garment or the parent of several.
2. Check the garments to include.
3. Click **Edit Fit** to review the fit at weights **0**, **50** and **100**. This step is optional.
4. Click **Generate**.

<details>
<summary><b>Editor controls</b></summary>
<br>

- The Scene View shows **ShapeForge Edit Mode** while editing. Editing starts on **All Cloth**. To work on one garment, pick it from the cloth list or use **Select Cloth**.
- **Back** and **Resume Edit** switch views without discarding the draft.
- **Vertex Control** (<kbd>B</kbd>): click or box-select vertices, then drag the **Move** handle. <kbd>Shift</kbd> adds to the selection and <kbd>Ctrl</kbd>/<kbd>Cmd</kbd> subtracts from it.
- **Straighten Span:** click one attachment point, the middle of the strip, then the other attachment point. Adjust **Strip half-width** and **Span strength** before applying.
- **Brushes:** <kbd>Shift</kbd> + scroll changes the size. <kbd>Esc</kbd> cancels a stroke.
- **End Edit** closes a draft with no pending changes. Otherwise, choose **Save Corrections** or **Discard**.

</details>

## How it works

The Wrap solver moves each garment with a smooth motion field around the body instead of copying the motion of the closest skin point:

- **Distance-aware field.** Each garment vertex takes the area-weighted Gaussian average of the body's motion around it in 3D. The average is narrow for cloth on the skin and widens with the gap, so tight cloth follows the body closely and loose cloth follows its overall shape.
- **Coherent motion.** Because the field is smooth in space, cloth across a crease cannot fold into a flap, and layers, seams and small parts lying together move together.
- **Contact.** Cloth that would end up inside the shaped body is pushed out to its surface, and the push is smoothed into the cloth around it.

Each outfit piece has its own method menu in the piece list, grouped by use, with a description on hover:

| Method | Use it for |
|---|---|
| **Wrap** | Most clothes. The clothing hugs the body the way the outfit creator's own shape keys do. Recommended and the default. |
| **Wrap Smooth** | Bra bands, the strip between the cups, necklines and straps that look wavy or bent with plain Wrap. |
| **Wrap Stiff** | Belts, harnesses, chokers, O-rings, buckles and other hard parts that should not bend. |
| **Fabric** | Loose hoodies, jackets and tops that should hang instead of sticking to the body. On tight pieces, edges under the bust stay lower than with Wrap. |

Pieces start on the method that suits them. Belts, straps, chokers, chains and rings start on **Wrap Stiff**, recognised by name or by shape: thin bands and small solid parts. Bras and bikinis start on **Wrap Smooth**, recognised by name. These picks show in italics, with the reason on hover, and choosing another method overrides them. Other pieces use the default method set under **Advanced**.

Every method was scored against shapes the outfit creators made themselves. Drape and the classic Barycentric, Weighted and RBF transfers scored well below these four and are no longer offered; saved choices of them switch to Wrap.

## Compatibility

| Component | Details |
|---|---|
| **Unity** | Unity 6, developed and validated on 6000.0.67f1. Editor only. |
| **VRChat Avatars SDK** | Optional. Version 3.11.0-beta.1 was used in earlier integration testing. |
| **Modular Avatar** | Optional. Version 1.19.0 was used in earlier integration testing. |

## Limitations

- Clothing must be made for the same character model. ShapeForge does not refit clothing between different models.
- Tightly fitted areas, thin straps and stacked layers can still intersect. The clipping check flags likely problems but cannot cover every animation pose.
- Source blendshapes with negative frame weights are not supported.
- Layered clothing and multi-frame shapes take longer to generate.

## Development

The editor tool is written in C# and lives in [`Assets/ShapeForge`](Assets/ShapeForge). Automated checks and test tools are in [`Validation`](Validation). Solver changes are tested against blendshapes that clothing creators sculpted by hand. See the [changelog](CHANGELOG.md) for the release history.

**Reporting an issue:** include your Unity version, package versions, blendshape weights, the transfer method and, if you are permitted to share one, a reproduction.

---

<div align="center">

Released under the [MIT license](LICENSE).

</div>
