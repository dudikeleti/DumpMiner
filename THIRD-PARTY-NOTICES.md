# Third-party notices

DumpMiner uses the open-source components listed below. They are distributed with
DumpMiner's binaries under their own licenses. Test-only dependencies are not
distributed and are not listed.

| Component | Version | License | Copyright | Source |
|---|---|---|---|---|
| Microsoft.Diagnostics.Runtime (ClrMD) | 4.2.751201 | MIT | .NET Foundation and Contributors | https://github.com/microsoft/clrmd |
| ICSharpCode.Decompiler | 11.3.0.10298 | MIT | AlphaSierraPapa for the SharpDevelop Team | https://github.com/icsharpcode/ILSpy |
| Iced | 1.22.0 | MIT | iced project and contributors | https://github.com/icedland/iced |
| Microsoft.ILVerification | 11.0.1 | MIT | Microsoft Corporation | https://github.com/dotnet/runtime |
| Microsoft.Diagnostics.NETCore.Client | 0.2.756701 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/diagnostics |
| System.CommandLine | 3.0.1 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/command-line-api |
| Microsoft.Bcl.AsyncInterfaces | 10.0.3 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/dotnet |
| System.Memory.Data | 10.0.10 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/dotnet |
| System.Security.Cryptography.ProtectedData | 4.5.0 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/corefx |
| Azure.Core | 1.53.0 | MIT | Microsoft Corporation | https://github.com/Azure/azure-sdk-for-net |
| Azure.Identity | 1.21.0 | MIT | Microsoft Corporation | https://github.com/Azure/azure-sdk-for-net |
| System.ClientModel | 1.16.0 | MIT | Microsoft Corporation | https://github.com/Azure/azure-sdk-for-net |
| Microsoft.Identity.Client | 4.83.1 | MIT | Microsoft Corporation | https://github.com/AzureAD/microsoft-authentication-library-for-dotnet |
| Microsoft.Identity.Client.Extensions.Msal | 4.83.1 | MIT | Microsoft Corporation | https://github.com/AzureAD/microsoft-authentication-library-for-dotnet |
| Microsoft.IdentityModel.Abstractions | 8.14.0 | MIT | Microsoft Corporation | https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet |
| Microsoft.Security.AntiSSRF | 1.0.0 | MIT | Microsoft Corporation | https://github.com/microsoft/AntiSSRF |
| Microsoft.Extensions.AI | 11.1.0 | MIT | Microsoft Corporation | https://github.com/dotnet/extensions |
| Microsoft.Extensions.AI.Abstractions | 11.1.0 | MIT | Microsoft Corporation | https://github.com/dotnet/extensions |
| Microsoft.Extensions.AI.OpenAI | 11.1.0 | MIT | Microsoft Corporation | https://github.com/dotnet/extensions |
| System.Numerics.Tensors | 11.0.1 | MIT | Microsoft Corporation | https://github.com/dotnet/dotnet |
| OpenAI | 2.15.0 | MIT | OpenAI | https://github.com/openai/openai-dotnet |
| OllamaSharp | 5.5.7 | MIT | Andreas Wäscher | https://github.com/awaescher/OllamaSharp |
| ModelContextProtocol.Core | 2.5.0 | Apache-2.0 | Model Context Protocol a Series of LF Projects, LLC. | https://github.com/modelcontextprotocol/csharp-sdk |

The Azure and identity packages are dependencies of ClrMD, which uses them to
authenticate to private symbol servers.

Iced decodes and formats the x64 native code of methods for `dumpminer method`;
ICSharpCode.Decompiler turns a module of the dump back into C# for `dumpminer decompile`.
Microsoft.ILVerification (ILVerify) checks the evaluation stack and the types of
a method's IL for `dumpminer method` and rule DM0014. DumpMiner's checks of how
exception clauses lie and nest are adapted from ILVerify's source in
dotnet/runtime, and its reading of the metadata the runtime changed follows the
runtime's documented data contracts (`docs/design/datacontracts` in
dotnet/runtime); both are MIT, .NET Foundation and Contributors.

Microsoft.Extensions.AI, OpenAI and OllamaSharp are used by `dumpminer explain`
to talk to a language model; System.Numerics.Tensors is a dependency of
Microsoft.Extensions.AI.

### The desktop app

The desktop app ([docs/desktop.md](docs/desktop.md)) adds the components below,
which its page and its shell are built from. Its installers carry
`THIRD-PARTY-NOTICES.txt`, written by
[`desktop/scripts/notices.mjs`](desktop/scripts/notices.mjs) from what each
build ships: the NuGet packages and the .NET runtime of the self-contained
`dumpminer`, the Rust crates linked into the shell for that system, and the
npm packages and fonts bundled into the page, each with its license text.

| Component | Version | License | Copyright | Source |
|---|---|---|---|---|
| React, React DOM | 19.3.1 | MIT | Meta Platforms, Inc. and affiliates | https://github.com/facebook/react |
| React Aria Components | 1.23.0 | Apache-2.0 | Adobe | https://github.com/adobe/react-spectrum |
| IBM Plex Sans, IBM Plex Mono (fonts, packaged by Fontsource) | 5.3.1, 5.3.2 | OFL-1.1 | IBM Corp. | https://github.com/IBM/plex |
| Schibsted Grotesk (font, packaged by Fontsource) | 5.3.1 | OFL-1.1 | The Schibsted-Grotesk Project Authors | https://github.com/schibsted/schibsted-grotesk |
| Newsreader (font, packaged by Fontsource) | 5.3.1 | OFL-1.1 | The Newsreader Project Authors | https://github.com/productiontype/Newsreader |
| Atkinson Hyperlegible Next (font, packaged by Fontsource) | 5.3.1 | OFL-1.1 | The Atkinson Hyperlegible Next Project Authors | https://github.com/googlefonts/atkinson-hyperlegible-next |
| Tauri, @tauri-apps/api | 2.13.1, 2.13.0 | Apache-2.0 OR MIT | The Tauri Programme within The Commons Conservancy | https://github.com/tauri-apps/tauri |
| tauri-plugin-dialog, @tauri-apps/plugin-dialog | 2.9.0 | Apache-2.0 OR MIT | The Tauri Programme within The Commons Conservancy | https://github.com/tauri-apps/plugins-workspace |
| serde | 1.0.230 | MIT OR Apache-2.0 | Erick Tryzelaar and David Tolnay | https://github.com/serde-rs/serde |

ModelContextProtocol.Core implements the Model Context Protocol for `dumpminer mcp`.
It is licensed under the Apache License 2.0, the same license as DumpMiner; its
text is in [LICENSE](LICENSE). The package has no NOTICE file.

When a dependency changes, this file must be updated in the same pull request.

## MIT License

```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
