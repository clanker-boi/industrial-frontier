# Offline game-compatibility check

`scripts/Test-GameCompat.ps1` answers one question before any game launch on a new SE2 build: does every game type
and member our plugin DLLs reference still exist, with the same signature, in that build? It never starts or loads
the game. It reads the plugin and the game assemblies as metadata only, so it also runs against the metadata-only
reference stubs (`scripts/Publish-RefStubs.ps1`). It takes seconds.

The checker is `tools/IndustrialFrontier.CompatCheck`. It is a developer tool and never ships. It is an independent
re-implementation, on System.Reflection.Metadata, of the reference check in Keen's MIT-licensed prototype-engineers
toolkit (`core/References.cs`). The notice is in `CompatChecker.cs`. It uses no patching library and no toolkit code
at runtime.

## What it reports

Each plugin DLL gets a list of the game assemblies it references, with the referenced and found versions and the
number of types and members it checked. It reports these breaks:

| Kind | Meaning |
| --- | --- |
| `MissingAssembly` | A referenced assembly is not in the game build, the framework or the plugin's folder, or a referenced first-party assembly (below) is not beside the checked DLL. |
| `MissingType` | A referenced game type is gone, and no type forwarder points to it. |
| `MissingMember` | No field or method of that name exists on the type or its game base types. |
| `SignatureMismatch` | The name exists, but with different parameter, return or field types (the old and new signatures are both printed), or a field switched between static and instance (the plugin's IL opcodes show which one it uses), or a game type switched between class and struct (every plugin signature records which one it expects). |
| `InaccessibleType` / `InaccessibleMember` | The checker cannot establish that the plugin can access the type or member. A protected nested type needs every plugin type that mentions it to derive from its outer type. An `InternalsVisibleTo` entry with `PublicKey=` never admits our unsigned plugin. A plugin override of a game virtual that became internal or private is reported too. |
| `SealedBaseType` | A plugin class derives from a game class that is now sealed. |
| `NotImplemented` | A game base class or interface gained an abstract member that a plugin class does not implement. Only a real override satisfies an abstract member, and only a public virtual method (or an explicit implementation) satisfies an interface member: a non-virtual method, plugin or game, never does. Explicit implementations match by interface, name and full signature, so a new overload is not taken for an implemented member. |
| `OverridesSealed` / `OverrideTargetMissing` | A plugin override targets a game virtual that is now sealed, or no longer exists (the game would never call it). |
| `CallsAbstract` | The plugin calls a game method non-virtually (`base.M()`, `ldftn`) that is now abstract, or creates an instance of a game type that is now abstract. |
| `ConstraintMismatch` | The generic constraints of a game method a plugin method overrides or implements changed, or a constrained game generic parameter is instantiated with an argument the checker cannot prove satisfies the constraints, or a constrained plugin generic is instantiated with a game type that may no longer satisfy the plugin's constraints. A plugin type parameter used as an argument must carry constraints that imply the game's. A signature the checker cannot decode is reported here too. |

For each break it lists the plugin methods that use it. The exit code is 0 when there are no breaks and 1 when
there is at least one. Bad input, such as no game build or a missing DLL, stops with an error.

The rule throughout: a false pass is worse than a false reject. When the checker cannot prove something, it
reports a break.

The check covers the binary contract only: names, signatures, accessibility and inheritance. It cannot see
behaviour changes, renamed content or definitions, or members we reach by reflection. A pass covers the metadata checks the tool performs; run the usual playtests after a pass.
Protected access requires a proven descendant and receiver. The checker recognizes argument-free uses on
the caller's own instance, calls that forward arguments to the exact direct base constructor, and argument-free
uses from a nested type through a field typed as the enclosing descendant. Other valid protected access patterns
can fail when the checker cannot prove the receiver. Constructors must resolve on their declaring type. For
other members, lookup can resolve a match on a known ancestor and fails if it cannot resolve a required member
before reaching an unknown ancestor. Generic constraints are proven through plugin and game metadata only: a
framework type as the argument of a constrained game or plugin parameter cannot be proven and is reported (a false
reject) unless the constraint is trivially met. The constraints of framework generics are not read, so a game type
that stops satisfying one (other than by a class/struct switch, which is reported) is a known gap.

### First-party assemblies

Our own assemblies, `IndustrialFrontier.SE2.Plugin` and `IndustrialFrontier.Core` (plus any `-FirstParty` /
`--first-party` names), are first-party. When a checked DLL references one (the Dev LedgerDriver references the
plugin), it is read from beside the checked DLL. A game constraint such as `Entity.TryGet<T>() where T : Component`,
instantiated with a plugin type, is then proved through that type's game base types. The first-party assembly's own
members are not game members and are not verified, and a game build assembly of the same name is always checked as
the game's. A referenced first-party assembly that is missing from beside the checked DLL fails the check.

## Usage

```powershell
# Build the Player and Dev plugins (and, against an installed game, the Dev LedgerDriver), then check them (no game launch):
pwsh ./scripts/Test-GameCompat.ps1

# Check DLLs you already have, against the install or a reference-stub folder:
pwsh ./scripts/Test-GameCompat.ps1 -GameDir <install>/Game2 -Plugin <old>/IndustrialFrontier.SE2.Plugin.dll
pwsh ./scripts/Test-GameCompat.ps1 -GameDir .local/ref-stubs/<steam build> -Plugin <dll>,<dll> -JsonReport .local/compat.json

# Check every DLL of a player package zip (the release zip):
pwsh ./scripts/Test-GameCompat.ps1 -GameDir .local/ref-stubs/<steam build> -Package <release zip>
```

`-Package` checks a zip that holds exactly the allow-listed assemblies, `IndustrialFrontier.SE2.Plugin.dll` and
`IndustrialFrontier.Core.dll`, at its root. Any other DLL or EXE (by name or by an MZ header), anywhere in the zip, two entries
with the same name (case ignored), or a missing allow-listed DLL fails the check with exit 1, because an unchecked
assembly would be a false pass.

`-GameDir` takes the retail `Game2` folder (or the install root), or a stub folder (one is recognised by its
`ref-stubs.json`). Without `-Plugin`, the script builds both flavors into `.local/compat-check/<Configuration>/`, which
is git-ignored, and checks them. The JSON report contains file names only.

## Update day

DLLs freshly built against the new build always match it, so the useful check is on the DLLs built *before* the
update:

1. **Before the update.** Run `pwsh ./scripts/Test-GameCompat.ps1` once. It must pass. The built Player and Dev DLLs
   stay in `.local/compat-check/`. Copy them somewhere outside `.local/compat-check/` (for example
   `.local/compat-baseline/<steam build>/`), because the next default run overwrites them. The last release zip's
   DLLs work too.
2. **After Steam updates the game.** Check those copies against the new install:
   `pwsh ./scripts/Test-GameCompat.ps1 -Plugin .local/compat-baseline/<old build>/Player/IndustrialFrontier.SE2.Plugin.dll,.local/compat-baseline/<old build>/Dev/IndustrialFrontier.SE2.Plugin.dll`.
   - PASS: everything we bind to is still there. Rebuild, then go on to the normal playtests.
   - FAIL: the report lists every break and the plugin methods that use it. Fix those first. Do not launch the old
     plugin in the new build.
3. **Publishing stubs for the new build (owner, or an agent with the owner's go-ahead).** `scripts/Publish-RefStubs.ps1` checks the Player plugin it built
   against the new stubs before anything is pushed. A failure there stops the push. Pass the old DLLs to see their
   breaks against the new build in the same run:
   `pwsh ./scripts/Publish-RefStubs.ps1 -Verify -CompatPlugin <old Player dll>`. Breaks in `-CompatPlugin` DLLs are
   reported but do not stop the push: they are the list of things to fix for the new build.

## Where it runs

- **Pull-request CI** (`ci.yml`) runs the unit tests (`tests/IndustrialFrontier.CompatCheck.Tests`, synthetic v1/v2
  assemblies emitted during the test) and `tests/scripts/Test-GameCompatCheck.ps1` (synthetic stub-layout folders).
  Hosted runners have no game and no stubs, so the installed-game part of that script prints SKIP.
- **Release CI** (`release.yml`) checks the packaged zip (`-Package`) against the fetched stubs of the pinned build,
  after the build and before the draft release. A break, or a DLL that is not allow-listed, fails the release. `tests/scripts/Test-ReleaseWorkflow.ps1`
  enforces that this step exists, runs in that order and fails the run.
- **Locally**, `tests/scripts/Test-GameCompatCheck.ps1` also checks the Player and Dev builds against the installed
  game when one is found.

No game DLL, stub or decompiled code is used by the tests or committed. The synthetic assemblies are written to
temporary or git-ignored folders and deleted afterwards.
