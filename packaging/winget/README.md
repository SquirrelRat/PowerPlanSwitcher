# winget packaging notes

These are the in-repo copies of the [winget-pkgs](https://github.com/microsoft/winget-pkgs)
manifests for `SquirrelRat.PowerPlanSwitcher`. They are templates: the
`InstallerUrl` points at the self-contained release asset, and
`InstallerSha256` is a placeholder that must be filled in for each release
before submitting.

## Per release

1. Tag `vX.Y.Z` and let `.github/workflows/release.yml` publish
   `PowerPlanSwitcher-selfcontained.exe` (+ `.sha256`) to the GitHub release.
2. In `SquirrelRat.PowerPlanSwitcher.installer.yaml` (and the other two
   manifests): set `PackageVersion` to `X.Y.Z`, replace the `v0.5.0` segment
   of `InstallerUrl`, and set `InstallerSha256` to the hash from the
   `.sha256` asset (uppercase hex, no filename).
3. Validate locally (optional):

   ```powershell
   winget validate --manifest packaging\winget
   ```

4. Copy the three manifests into
   `microsoft/winget-pkgs/manifests/s/SquirrelRat/PowerPlanSwitcher/X.Y.Z/`
   and open a pull request there. Note winget's git-history requirements for
   new packages (author must have some merged PRs in other repos).

## Why the self-contained asset?

The in-app updater swaps in the framework-dependent `PowerPlanSwitcher.exe`
(needs the .NET 8 Desktop Runtime). Direct installs should not need a runtime
prerequisite, so winget's `InstallerUrl` uses
`PowerPlanSwitcher-selfcontained.exe` instead. Both are produced by the same
release workflow.

## Signing

Releases are currently unsigned, so first launch shows the SmartScreen
"Windows protected your PC" prompt (choose *More info → Run anyway*). The
updater verifies Authenticode when a signature is present and logs a warning
for unsigned downloads. Signing the published exe with a code-signing
certificate would remove the warning and let the updater enforce the
signature.
