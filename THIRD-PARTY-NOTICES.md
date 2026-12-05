# Third-party notices

DumpMiner uses the open-source components listed below. They are distributed with
DumpMiner's binaries under their own licenses. Test-only dependencies are not
distributed and are not listed.

| Component | Version | License | Copyright | Source |
|---|---|---|---|---|
| Microsoft.Diagnostics.Runtime (ClrMD) | 4.2.751201 | MIT | .NET Foundation and Contributors | https://github.com/microsoft/clrmd |
| Microsoft.Diagnostics.NETCore.Client | 0.2.661903 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/diagnostics |
| System.CommandLine | 3.0.0 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/command-line-api |
| Microsoft.Bcl.AsyncInterfaces | 10.0.3 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/dotnet |
| System.Memory.Data | 10.0.3 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/dotnet |
| System.Security.Cryptography.ProtectedData | 4.5.0 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/corefx |
| Azure.Core | 1.53.0 | MIT | Microsoft Corporation | https://github.com/Azure/azure-sdk-for-net |
| Azure.Identity | 1.21.0 | MIT | Microsoft Corporation | https://github.com/Azure/azure-sdk-for-net |
| System.ClientModel | 1.10.0 | MIT | Microsoft Corporation | https://github.com/Azure/azure-sdk-for-net |
| Microsoft.Identity.Client | 4.83.1 | MIT | Microsoft Corporation | https://github.com/AzureAD/microsoft-authentication-library-for-dotnet |
| Microsoft.Identity.Client.Extensions.Msal | 4.83.1 | MIT | Microsoft Corporation | https://github.com/AzureAD/microsoft-authentication-library-for-dotnet |
| Microsoft.IdentityModel.Abstractions | 8.14.0 | MIT | Microsoft Corporation | https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet |
| Microsoft.Security.AntiSSRF | 1.0.0 | MIT | Microsoft Corporation | https://github.com/microsoft/AntiSSRF |

The Azure and identity packages are dependencies of ClrMD, which uses them to
authenticate to private symbol servers.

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
