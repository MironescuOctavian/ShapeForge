# Installation and release workflow

## Install in Unity 2022.3 or Unity 6

1. Download the latest ShapeForge .unitypackage from GitHub Releases.
2. Open Assets → Import Package → Custom Package and select the file.
3. Import everything: the tool folder Assets/ShapeForge and the solver package Packages/com.mironescuoctavian.shapeforge, which the tool needs to compile. For an existing installation, move the old tool folder to Assets/ShapeForge in Unity before importing. This preserves folder and script GUIDs and avoids duplicate scripts. Back up any generated meshes first.
4. Open Tools → ShapeForge → Blendshape Generator.
5. Select the avatar body, outfit and source shape, then click Edit Fit to review the fit or Generate to save it.

## Build the package

Copy the tracked Assets/ShapeForge folder with its .meta files, and Packages/com.mironescuoctavian.shapeforge, into a clean Unity 6000.0.67f1 project. Use only tracked files, so generated meshes in Assets/ShapeForge/Generated stay out. Export both folders together with AssetDatabase.ExportPackage and ExportPackageOptions.Recurse, without dependencies, and name the file ShapeForge-<version>.unitypackage. Set the same version in CHANGELOG.md and in the solver's package.json first. List the package contents before publishing: every ShapeForge Editor script, the shader, both READMEs, package.json and the solver scripts with their metadata, and nothing else.

## Clean project check

Import the package into a second scratch project, once in Unity 6 and once in Unity 2022.3. Once import has completed, place Validation/AccuracyChecks.cs under Assets/Editor. Run Unity batch mode with -executeMethod AccuracyChecks.Run and require exit code zero plus the SHAPEFORGE ACCURACY CHECKS PASSED log marker. Open the generator and Edit mode in a graphical editor when testing interface changes.

## GitHub release

After approval, create the version tag from the verified commit and open a release on GitHub. Attach the tested package, provide its SHA-256 and include the matching changelog and compatibility details. A development branch push does not create a release.
