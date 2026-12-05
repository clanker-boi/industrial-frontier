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

I have two questions:

1. **Building in CI.** Today I build releases on my own PC against my
   installed game, because hosted CI has no game assemblies. Would you allow
   us to keep the SE2 DLLs our plugin references, or reference assemblies
   generated from them, in a private GitHub repository used only by our CI to
   build this free plugin? They would never be published or shipped. If you
   would rather we did not, we will keep building locally.
2. **The Prototype Hub.** Would you consider listing Industrial Frontier in
   the SE2 Prototype Hub? I am happy to follow any packaging or review
   requirements you have.

Thank you for opening up plugins in SE2, and for the toolkit.

Best regards,
PrestonGardner5081
