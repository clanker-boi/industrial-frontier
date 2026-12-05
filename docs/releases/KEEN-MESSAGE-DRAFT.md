# Draft message to Keen Software House

Draft for the owner to send. It follows owner decision Q6 in
[R00.5-INSTALLABLE](R00.5-INSTALLABLE.md). Nothing waits on the reply.

---

**Subject:** Free SE2 plugin "Industrial Frontier": a CI question and the Prototype Hub

Hello,

I make Industrial Frontier, a free plugin for Space Engineers 2 that adds an
industry and economy layer. The source is on GitHub under the MIT
licence: https://github.com/clanker-boi/industrial-frontier

It loads through your official `-plugins:` launch argument, uses no Harmony
or patching, and the release zip ships only our own DLLs. No game files are
included; references resolve against the player's own install, as EULA
section 9A describes.

I have one note and two questions:

1. **Building in CI.** Hosted CI has no game assemblies. So I generate
   reference stubs of the 14 SE2 assemblies the plugin compiles against, on my
   own PC from my own install. The stubs are metadata only: public type and
   member signatures, with no method bodies, resources or data. They live in a
   private GitHub repository. Only a release-only workflow reads them, after
   I approve each run, to build this free plugin. The stubs are never
   published, shipped or put in build artifacts, and the release zip still
   contains only our DLLs. I read "a lawful local installation" in 9A.1 as
   local to the build. If you would rather I did not do this, tell me: I will
   delete the repository and build releases on my PC again.
2. **The Prototype Hub.** Would you consider listing Industrial Frontier in
   the SE2 Prototype Hub? I am happy to follow any packaging or review
   requirements you have.
3. **Harmony and the module blacklist.** Your toolkit template and the Hub
   plugins ship `0Harmony.dll` 2.3.6. On build 4.0.0.3169, a plugin made from
   the template loads Harmony and patches fine. But the module blacklist in
   `CoreSystems` lists `0Harmony.dll` (its comment calls it a temporary hotfix,
   SE2-34320), so the game logs a warning, and Release builds then turn that
   warning into a shutdown exception and the crash-report path. Is that
   intended for Hub and template plugins, and is a fix or an allowlist
   planned? Until I hear from you, Industrial Frontier stays without Harmony.

Thank you for opening up plugins in SE2, and for the toolkit.

Best regards,
PrestonGardner5081
