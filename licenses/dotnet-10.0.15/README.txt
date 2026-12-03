Media M8 - .NET apphost notices
================================

Media M8 (since v0.5.0) is a framework-dependent single-file Windows x64 application.
The executable contains our application and the native .NET apphost, not
Microsoft.NETCore.App or Microsoft.WindowsDesktop.App runtime libraries.
Install Microsoft .NET 10 Desktop Runtime (x64) directly from Microsoft:
https://dotnet.microsoft.com/en-us/download/dotnet/10.0

The application source is licensed under the MIT license (see LICENSE).
The ordinary apphost is not the self-contained singlefilehost with embedded
CoreCLR. Microsoft's Windows binary licensing guidance identifies the MIT
license for other binaries:
https://github.com/dotnet/core/blob/main/license-information-windows.md

The host pack had no separate local licence/notice files in the prior inventory.
We conservatively include the full corresponding runtime repository MIT licence
and third-party notices for the apphost, rather than claiming that every
component listed in the upstream notice is actually linked into the host.

NETCore-LICENSE.txt
  https://github.com/dotnet/runtime/blob/v10.0.15/LICENSE.TXT
  Git blob: 984713a49622a96da110443c15477613bc12656b
  SHA256: d7a68596ab69b06f51ca278a6545148e4269a9381c26d597c13df5d88e08cf5b

NETCore-THIRD-PARTY-NOTICES.txt
  https://github.com/dotnet/runtime/blob/v10.0.15/THIRD-PARTY-NOTICES.TXT
  Git blob: 1e194f3b353a4fa1b369e843975a1e94ba90addc
  SHA256: 6d15e10a101c6bfff2ab4429ed061bf76c456fc4b23ad6b03e0d0f8377148a21

Microsoft supplies and licenses the separately installed desktop runtime.
Media M8 does not bundle, download or install that runtime. The host is built
from the reviewed Microsoft.NETCore.App.Host.win-x64 10.0.15 pack; the runtime
on the user's machine can receive compatible .NET 10 patches independently.
The release must verify the actual host identity and application-only payload.
Earlier self-contained releases require separate historical licensing review.
