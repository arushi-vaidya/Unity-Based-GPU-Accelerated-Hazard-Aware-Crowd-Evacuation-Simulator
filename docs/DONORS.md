# Donors and provenance

No third-party source files were copied into `native/` during this implementation pass.

The browser app uses its existing npm dependencies listed in `package.json`. The Unity project retains its existing Unity packages and the Barking Dog asset package.

The planned CUDA/OpenXR donor repositories from the project plans remain references only until their exact commit, license, and adapted-file list are recorded. In particular, AGPL/LGPL sources must not be copied into the native implementation without a licensing decision.

When adapting a donor, add:

```text
source repository:
commit or release:
license:
copied/adapted files:
local modifications:
reason for use:
```

The native CUDA kernels currently written in `native/cuda/` are original project code and do not claim donor provenance.
