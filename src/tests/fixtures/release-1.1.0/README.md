# release-1.1.0: the engine of the published v1.1.0

`Engine.ps1` and `profiles.json` are byte-identical copies of `src/app` in the published v1.1.0 source package. SHA-256:

- `Engine.ps1` — `e2c2b824f8c0e7352a0ffc65fd5b2cca21076f3deb615c1d654e25fff8113c6e`
- `profiles.json` — `0708ebcab2a9fb7a810b33c109e41156c7c726af05633a31c7a4f3ad633cf5a4`

`src/tests/Journal.Compat.Tests.ps1` (JC-1) loads this engine and requires it to read and restore every journal written by the current engine. A user who goes back from a newer version to 1.1.0 must still be able to disconnect the bridge.

Do not edit these files. Not to be confused with `../baseline-1.1.0`, which is an early internal iteration.
