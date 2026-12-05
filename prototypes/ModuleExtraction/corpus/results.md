# Module extraction corpus results

> Snapshot of the first full run (2026-12-05, Windows 11 x64, .NET 10.0.15 / 8.0.34 / Framework 4.8.10008, modx at d230041 plus the --legacy-exe / FindTruth fixes that are now in 9f43487).
> The `arch` and `dyn` columns were added to the generator after this run and are empty here.


Cells: produced / metadata valid / metadata identical to truth / IL identical to truth, out of N managed modules.
Truth = the original file with the same TimeDateStamp + SizeOfImage. Dump kinds: see README.md.

| case | dump | MB | CLR | arch | N | dyn | new | legacy | sos | new ms | legacy ms (exit, peak MB) | sos ms |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| aspnet-fx-x64 | cdb-ma | 221 | Desktop 4.8.10008.0 |  | 35 |  | 35/35/35/34 | 35/35/35/34 | 35/35/35/34 | 490 | 966 (0, 419) | 1359 |
| aspnet-fx-x64 | dd-full | 222 | Desktop 4.8.10008.0 |  | 35 |  | 35/35/35/34 | 35/35/35/34 | 35/35/35/34 | 461 | 929 (0, 428) | 1724 |
| aspnet-fx-x64 | dd-heap | 91 | Desktop 4.8.10008.0 |  | 30 |  | 6/6/6/6 | 0/0/0/0 | 30/7/7/7 | 180 | 374 (0, 30) | 47683 |
| aspnet-fx-x64 | dd-mini | 23 | Desktop 4.8.10008.0 |  | 30 |  | 0/0/0/0 | 0/0/0/0 | 30/0/0/0 | 115 | 210 (0, 0) | 5680 |
| aspnet-fx-x64 | pd-ma | 221 | Desktop 4.8.10008.0 |  | 35 |  | 35/35/35/34 | 35/35/35/34 | 35/35/35/34 | 519 | 981 (0, 424) | 1245 |
| aspnet-fx-x64 | pd-mm | 23 | Desktop 4.8.10008.0 |  | 30 |  | 0/0/0/0 | 0/0/0/0 | 30/1/1/1 | 125 | 466 (0, 31) | 6525 |
| aspnet-fx-x64 | pd-mp | 1 |  |  | 0 |  | 0/0/0/0 | 0/0/0/0 | 0/0/0/0 | 47 | 112 (0, 0) | 542 |
| core10-2gb | dd-full | 2707 | Core 10.0.1526.53008 |  | 20 |  | 20/20/20/20 | 19/19/19/19 | 20/20/20/20 | 343 | 447 (0, 143) | 824 |
| core10-2gb | dd-heap | 2609 | Core 10.0.1526.53008 |  | 20 |  | 1/1/1/1 | 0/0/0/0 | 20/11/11/11 | 124 | 373 (0, 30) | 3714 |
| core10-2gb | dd-mini | 2 | Core 10.0.1526.53008 |  | 20 |  | 0/0/0/0 | 0/0/0/0 | 20/9/9/9 | 93 | 173 (0, 0) | 5388 |
| core10-2gb | pd-ma | 2707 | Core 10.0.1526.53008 |  | 20 |  | 20/20/20/20 | 19/19/19/19 | 20/20/20/20 | 381 | 553 (0, 128) | 856 |
| core10-single | dd-full | 108 | Core 10.0.1526.53008 |  | 20 |  | 20/20/17/17 | 16/16/16/16 | 20/20/17/17 | 186 | 484 (0, 138) | 828 |
| core10-single | dd-heap | 10 | Core 10.0.1526.53008 |  | 20 |  | 4/4/1/1 | 0/0/0/0 | 20/12/9/9 | 107 | 220 (0, 0) | 3010 |
| core10-single | dd-mini | 2 | Core 10.0.1526.53008 |  | 20 |  | 0/0/0/0 | 0/0/0/0 | 20/8/8/8 | 97 | 181 (0, 0) | 1825 |
| core10-single | pd-ma | 108 | Core 10.0.1526.53008 |  | 20 |  | 20/20/17/17 | 16/16/16/16 | 20/20/17/17 | 174 | 399 (0, 119) | 814 |
| core10-x64 | dd-full | 108 | Core 10.0.1526.53008 |  | 20 |  | 20/20/20/20 | 19/19/19/19 | 20/20/20/20 | 194 | 593 (0, 127) | 821 |
| core10-x64 | dd-heap | 11 | Core 10.0.1526.53008 |  | 20 |  | 1/1/1/1 | 0/0/0/0 | 20/11/11/11 | 103 | 227 (0, 30) | 11598 |
| core10-x64 | dd-mini | 2 | Core 10.0.1526.53008 |  | 20 |  | 0/0/0/0 | 0/0/0/0 | 20/9/9/9 | 94 | 194 (0, 0) | 3581 |
| core10-x64 | pd-ma | 108 | Core 10.0.1526.53008 |  | 20 |  | 20/20/20/20 | 19/19/19/19 | 20/20/20/20 | 165 | 427 (0, 125) | 828 |
| core10-x86 | cdb-ma | 95 | Core 10.0.1526.53008 |  | 20 |  | 20/20/20/20 | 19/19/19/19 | 20/20/20/20 | 220 | 453 (0, 131) | 892 |
| core10-x86 | dd-full | 95 | Core 10.0.1526.53008 |  | 20 |  | 20/20/20/20 | 19/19/19/19 | 20/20/20/20 | 2557 | 436 (0, 113) | 900 |
| core10-x86 | dd-heap | 7 | Core 10.0.1526.53008 |  | 20 |  | 1/1/1/1 | 0/0/0/0 | 20/10/10/10 | 140 | 228 (0, 31) | 36709 |
| core10-x86 | dd-mini | 1 | Core 10.0.1526.53008 |  | 20 |  | 0/0/0/0 | 0/0/0/0 | 20/9/9/9 | 138 | 178 (0, 0) | 3697 |
| core10-x86 | dd64-full | 100 | Core 10.0.1526.53008 |  | 19 |  | 19/19/19/19 | 19/19/19/19 | 0/0/0/0 | 721 | 507 (0, 125) | 1459 |
| core10-x86 | dd64-heap | 5 | Core 0.0 |  | 0 |  | 0/0/0/0 | 0/0/0/0 | 0/0/0/0 | 116 | 219 (0, 31) | 1537 |
| core10-x86 | dd64-mini | 1 | Core 0.0 |  | 0 |  | 0/0/0/0 | 0/0/0/0 | 0/0/0/0 | 105 | 203 (0, 0) | 552 |
| core10-x86 | pd64-ma | 100 | Core 10.0.1526.53008 |  | 19 |  | 19/19/19/19 | 19/19/19/19 | 0/0/0/0 | 479 | 528 (0, 124) | 591 |
| core8-x64 | dd-full | 106 | Core 8.0.3426.52217 |  | 20 |  | 20/20/20/20 | 19/19/19/19 | 20/20/20/20 | 2986 | 493 (0, 116) | 317 |
| core8-x64 | dd-heap | 10 | Core 8.0.3426.52217 |  | 20 |  | 1/1/1/1 | 0/0/0/0 | 20/11/11/11 | 118 | 289 (0, 29) | 51394 |
| core8-x64 | dd-mini | 1 | Core 8.0.3426.52217 |  | 20 |  | 0/0/0/0 | 0/0/0/0 | 20/9/9/9 | 97 | 194 (0, 0) | 3472 |
| core8-x64 | pd-ma | 106 | Core 8.0.3426.52217 |  | 20 |  | 20/20/20/20 | 19/19/19/19 | 20/20/20/20 | 203 | 466 (0, 116) | 822 |
| fx-x64 | cdb-ma | 113 | Desktop 4.8.10008.0 |  | 6 |  | 6/6/6/6 | 5/5/5/5 | 6/6/6/6 | 236 | 473 (0, 239) | 905 |
| fx-x64 | dd-full | 113 | Desktop 4.8.10008.0 |  | 6 |  | 6/6/6/6 | 5/5/5/5 | 6/6/6/6 | 502 | 847 (0, 201) | 1591 |
| fx-x64 | dd-heap | 40 | Desktop 4.8.10008.0 |  | 6 |  | 3/3/3/3 | 0/0/0/0 | 6/5/5/5 | 468 | 837 (0, 30) | 2964 |
| fx-x64 | dd-mini | 9 | Desktop 4.8.10008.0 |  | 6 |  | 0/0/0/0 | 0/0/0/0 | 6/0/0/0 | 791 | 663 (0, 30) | 3307 |
| fx-x64 | pd-ma | 113 | Desktop 4.8.10008.0 |  | 6 |  | 6/6/6/6 | 5/5/5/5 | 6/6/6/6 | 253 | 510 (0, 201) | 887 |
| fx-x64 | pd-mm | 9 | Desktop 4.8.10008.0 |  | 6 |  | 0/0/0/0 | 0/0/0/0 | 6/2/2/2 | 387 | 327 (0, 29) | 3888 |
| fx-x64 | pd-mp | 0 |  |  | 0 |  | 0/0/0/0 | 0/0/0/0 | 0/0/0/0 | 58 | 151 (0, 0) | 553 |
| fx-x86 | cdb-ma | 94 | Desktop 4.8.10008.0 |  | 6 |  | 6/6/6/6 | 5/5/5/5 | 6/6/6/6 | 2408 | 388 (0, 115) | 1013 |
| fx-x86 | pd-mm | 6 | Desktop 0.0 |  | 0 |  | 0/0/0/0 | 0/0/0/0 | 0/0/0/0 | 117 | 207 (0, 0) | 553 |
| fx-x86 | pd64-ma | 97 | Desktop 4.8.10008.0 |  | 5 |  | 5/5/5/5 | 5/5/5/5 | 0/0/0/0 | 631 | 460 (0, 210) | 590 |
| fxmixed-x64 | cdb-ma | 113 | Desktop 4.8.10008.0 |  | 8 |  | 8/8/8/8 | 7/7/7/7 | 8/8/8/8 | 256 | 465 (0, 240) | 955 |
| fxmixed-x64 | pd-ma | 113 | Desktop 4.8.10008.0 |  | 8 |  | 8/8/8/8 | 7/7/7/7 | 8/8/8/8 | 258 | 571 (0, 192) | 936 |
| fxmixed-x64 | pd-mm | 9 | Desktop 4.8.10008.0 |  | 7 |  | 0/0/0/0 | 0/0/0/0 | 7/2/2/2 | 415 | 278 (0, 30) | 3800 |
| fxmixed-x64 | pd-mp | 0 |  |  | 0 |  | 0/0/0/0 | 0/0/0/0 | 0/0/0/0 | 41 | 109 (0, 0) | 546 |
| fxwin-x64 | cdb-ma | 212 | Desktop 4.8.10008.0 |  | 12 |  | 12/12/12/12 | 11/11/11/11 | 12/12/12/12 | 279 | 600 (0, 329) | 1618 |
| fxwin-x64 | dd-full | 214 | Desktop 4.8.10008.0 |  | 12 |  | 12/12/12/12 | 11/11/11/11 | 12/12/12/12 | 689 | 1235 (0, 363) | 2193 |
| fxwin-x64 | dd-heap | 83 | Desktop 4.8.10008.0 |  | 12 |  | 9/9/9/9 | 0/0/0/0 | 12/11/11/11 | 479 | 635 (0, 30) | 4180 |
| fxwin-x64 | dd-mini | 17 | Desktop 4.8.10008.0 |  | 12 |  | 0/0/0/0 | 0/0/0/0 | 12/0/0/0 | 630 | 429 (0, 30) | 5768 |
| fxwin-x64 | pd-ma | 212 | Desktop 4.8.10008.0 |  | 12 |  | 12/12/12/12 | 11/11/11/11 | 12/12/12/12 | 317 | 785 (0, 336) | 1896 |
| fxwin-x64 | pd-mm | 18 | Desktop 4.8.10008.0 |  | 12 |  | 0/0/0/0 | 0/0/0/0 | 12/3/3/3 | 433 | 506 (0, 31) | 6205 |
| fxwin-x64 | pd-mp | 0 |  |  | 0 |  | 0/0/0/0 | 0/0/0/0 | 0/0/0/0 | 50 | 129 (0, 0) | 549 |
| web10-x64 | dd-full | 181 | Core 10.0.1526.53008 |  | 105 |  | 105/105/105/105 | 104/104/104/104 | 105/105/105/105 | 433 | 1384 (0, 230) | 29892 |
| web10-x64 | dd-heap | 52 | Core 10.0.1526.53008 |  | 105 |  | 1/1/1/1 | 0/0/0/0 | 105/75/75/75 | 132 | 597 (0, 32) | 119057 |
| web10-x64 | dd-mini | 4 | Core 10.0.1526.53008 |  | 105 |  | 0/0/0/0 | 0/0/0/0 | 105/73/73/73 | 107 | 946 (0, 35) | 3217 |
| web10-x64 | pd-ma | 179 | Core 10.0.1526.53008 |  | 105 |  | 105/105/105/105 | 104/104/104/104 | 105/105/105/105 | 476 | 1908 (0, 215) | 1166 |
| win10-x64 | dd-full | 197 | Core 10.0.1526.53008 |  | 38 |  | 38/38/38/38 | 37/37/37/37 | 38/38/38/38 | 277 | 763 (0, 233) | 5168 |
| win10-x64 | dd-heap | 19 | Core 10.0.1526.53008 |  | 38 |  | 1/1/1/1 | 0/0/0/0 | 38/25/25/25 | 104 | 298 (0, 30) | 67578 |
| win10-x64 | dd-mini | 3 | Core 10.0.1526.53008 |  | 38 |  | 0/0/0/0 | 0/0/0/0 | 38/23/23/23 | 122 | 382 (0, 30) | 2853 |
| win10-x64 | pd-ma | 197 | Core 10.0.1526.53008 |  | 38 |  | 38/38/38/38 | 37/37/37/37 | 38/38/38/38 | 277 | 861 (0, 215) | 930 |

## Disagreement rows per dump

### aspnet-fx-x64 / cdb-ma (3 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| System.Data.dll | os | Unknown/Image | 0/867 | bodies 13072/13103, =truth | bodies 13072/13103, =truth | bodies 13072/13103, =truth |
| System.Data.dll | os+clr | Unknown/Image | 0/867 | bodies 13072/13103, =truth | bodies 13072/13103, =truth | bodies 13072/13103, =truth |
| System.Data.ni.dll | os | Unknown/Image | 0/2424 | bodies 13073/13103, DIFF md=True il=False | bodies 13073/13103, DIFF md=True il=False | bodies 13073/13103, DIFF md=True il=False |

### aspnet-fx-x64 / dd-full (3 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| System.Data.dll | os | Unknown/Image | 0/867 | bodies 13072/13103, =truth | bodies 13072/13103, =truth | bodies 13072/13103, =truth |
| System.Data.dll | os+clr | Unknown/Image | 0/867 | bodies 13072/13103, =truth | bodies 13072/13103, =truth | bodies 13072/13103, =truth |
| System.Data.ni.dll | os | Unknown/Image | 0/2424 | bodies 13073/13103, DIFF md=True il=False | bodies 13073/13103, DIFF md=True il=False | bodies 13073/13103, DIFF md=True il=False |

### aspnet-fx-x64 / dd-heap (30 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| AspHost.exe | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Caching.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| App_Code.ly16zuyi.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| App_global.asax.c2a6kmi7.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Configuration.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.Build.Utilities.v4.0.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| AspHost.EXE | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Xaml.Hosting.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| SMDiagnostics.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ServiceModel.Activation.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Drawing.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ServiceModel.Internals.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| App_Web_oxqon3ms.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| SiteLib.DLL | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| SiteData.DLL | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Web.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.XML.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Core.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.JScript.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Web.Mobile.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Web.Extensions.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ServiceModel.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Data.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Drawing.ni.dll | os+clr | Unknown/Image | 0/501 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Xml.ni.dll | os+clr | Unknown/Image | 0/2220 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Configuration.ni.dll | os+clr | Unknown/Image | 0/307 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Core.ni.dll | os+clr | Unknown/Image | 0/2675 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ni.dll | os+clr | Unknown/Image | 0/3193 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| mscorlib.ni.dll | os+clr | Unknown/Image | 0/5725 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### aspnet-fx-x64 / dd-mini (30 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| AspHost.exe | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Caching.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| App_Code.ly16zuyi.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| App_global.asax.c2a6kmi7.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Configuration.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.Build.Utilities.v4.0.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| AspHost.EXE | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Xaml.Hosting.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| SMDiagnostics.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ServiceModel.Activation.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Drawing.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ServiceModel.Internals.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| App_Web_oxqon3ms.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| SiteLib.DLL | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| SiteData.DLL | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Web.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is too small. |
| System.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.XML.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Core.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.JScript.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Web.Mobile.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Web.Extensions.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ServiceModel.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Data.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Drawing.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Xml.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Configuration.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Core.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| mscorlib.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |

### aspnet-fx-x64 / pd-ma (3 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| System.Data.dll | os | Unknown/Image | 0/867 | bodies 13072/13103, =truth | bodies 13072/13103, =truth | bodies 13072/13103, =truth |
| System.Data.dll | os+clr | Unknown/Image | 0/867 | bodies 13072/13103, =truth | bodies 13072/13103, =truth | bodies 13072/13103, =truth |
| System.Data.ni.dll | os | Unknown/Image | 0/2424 | bodies 13073/13103, DIFF md=True il=False | bodies 13073/13103, DIFF md=True il=False | bodies 13073/13103, DIFF md=True il=False |

### aspnet-fx-x64 / pd-mm (30 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| AspHost.exe | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Caching.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Configuration.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| App_Code.ly16zuyi.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| App_global.asax.c2a6kmi7.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| AspHost.EXE | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Xaml.Hosting.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| App_Web_oxqon3ms.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| SMDiagnostics.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.Build.Utilities.v4.0.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Drawing.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ServiceModel.Activation.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| SiteLib.DLL | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| SiteData.DLL | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ServiceModel.Internals.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Web.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.XML.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Core.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.JScript.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Web.Mobile.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Web.Extensions.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ServiceModel.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Data.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Drawing.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| System.Xml.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| System.Configuration.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Section too small. |
| System.Core.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| System.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| mscorlib.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Section too small. |

### aspnet-fx-x64 / pd-mp (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
|---|---|---|---|---|---|---|

### core10-2gb / dd-full (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### core10-2gb / dd-heap (20 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreApp.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibAlcLive.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibR2R.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### core10-2gb / dd-mini (20 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreApp.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is too small. |
| LibBytes.dll | +clr | Flat/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibAlcLive.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibR2R.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### core10-2gb / pd-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### core10-single / dd-full (4 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreApp.dll | +clr | Flat/Flat | 0/2 | ok | - | ok |
| LibR2R.dll | +clr | Flat/Flat | 0/2 | ok | - | ok |
| LibRef.dll | +clr | Flat/Flat | 0/2 | ok | - | ok |
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### core10-single / dd-heap (20 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreApp.dll | +clr | Flat/Flat | 0/2 | ok | - | ok |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibR2R.dll | +clr | Flat/Flat | 0/2 | ok | - | ok |
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | +clr | Flat/Flat | 0/2 | ok | - | ok |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |
| LibAlcLive.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### core10-single / dd-mini (20 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreApp.dll | +clr | Flat/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibR2R.dll | +clr | Flat/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | +clr | Flat/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibBytes.dll | +clr | Flat/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibAlcLive.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### core10-single / pd-ma (4 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreApp.dll | +clr | Flat/Flat | 0/2 | ok | - | ok |
| LibR2R.dll | +clr | Flat/Flat | 0/2 | ok | - | ok |
| LibRef.dll | +clr | Flat/Flat | 0/2 | ok | - | ok |
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### core10-x64 / dd-full (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### core10-x64 / dd-heap (20 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreApp.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibAlcLive.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibR2R.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### core10-x64 / dd-mini (20 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreApp.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is too small. |
| LibBytes.dll | +clr | Flat/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibAlcLive.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibR2R.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### core10-x64 / pd-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### core10-x86 / cdb-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### core10-x86 / dd-full (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### core10-x86 / dd-heap (20 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |
| LibAlcLive.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| CoreApp.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibR2R.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### core10-x86 / dd-mini (20 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibBytes.dll | +clr | Flat/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibAlcLive.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| CoreApp.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibR2R.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### core10-x86 / dd64-full (19 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| System.Runtime.Loader.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Threading.Thread.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| LibRef.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Reflection.Emit.ILGeneration.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Reflection.Primitives.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Text.Encoding.Extensions.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| LibFrom.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| LibAlcLive.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| CoreApp.dll | os | Unknown/Image | 0/5 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Runtime.dll | os | Unknown/Image | 0/11 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Runtime.InteropServices.dll | os | Unknown/Image | 0/24 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Private.CoreLib.dll | os | Unknown/Image | 0/3792 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Threading.dll | os | Unknown/Image | 0/17 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Reflection.Emit.dll | os | Unknown/Image | 0/69 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Diagnostics.Process.dll | os | Unknown/Image | 0/72 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Collections.dll | os | Unknown/Image | 0/66 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Console.dll | os | Unknown/Image | 0/36 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.ComponentModel.Primitives.dll | os | Unknown/Image | 0/16 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| LibR2R.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |

### core10-x86 / dd64-heap (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
|---|---|---|---|---|---|---|

### core10-x86 / dd64-mini (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
|---|---|---|---|---|---|---|

### core10-x86 / pd64-ma (19 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| System.Runtime.Loader.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Threading.Thread.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| LibRef.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Reflection.Emit.ILGeneration.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Reflection.Primitives.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Text.Encoding.Extensions.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| LibFrom.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| LibAlcLive.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| CoreApp.dll | os | Unknown/Image | 0/5 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Runtime.dll | os | Unknown/Image | 0/11 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Runtime.InteropServices.dll | os | Unknown/Image | 0/24 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Private.CoreLib.dll | os | Unknown/Image | 0/3792 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Threading.dll | os | Unknown/Image | 0/17 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Reflection.Emit.dll | os | Unknown/Image | 0/69 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Diagnostics.Process.dll | os | Unknown/Image | 0/72 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Collections.dll | os | Unknown/Image | 0/66 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.Console.dll | os | Unknown/Image | 0/36 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.ComponentModel.Primitives.dll | os | Unknown/Image | 0/16 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| LibR2R.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |

### core8-x64 / dd-full (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### core8-x64 / dd-heap (20 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreApp.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibAlcLive.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibR2R.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### core8-x64 / dd-mini (20 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreApp.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is too small. |
| LibBytes.dll | +clr | Flat/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibAlcLive.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibR2R.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### core8-x64 / pd-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### fx-x64 / cdb-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |

### fx-x64 / dd-full (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |

### fx-x64 / dd-heap (6 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| FxApp.exe | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibRef.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibFrom.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |
| System.ni.dll | os+clr | Unknown/Image | 0/3193 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| mscorlib.ni.dll | os+clr | Unknown/Image | 0/5725 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### fx-x64 / dd-mini (6 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| FxApp.exe | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is too small. |
| LibRef.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is too small. |
| LibFrom.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| module_2d2dd660000 | +clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| mscorlib.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |

### fx-x64 / pd-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |

### fx-x64 / pd-mm (6 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| FxApp.exe | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibRef.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibFrom.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| module_22e18400000 | +clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| mscorlib.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Section too small. |

### fx-x64 / pd-mp (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
|---|---|---|---|---|---|---|

### fx-x86 / cdb-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |

### fx-x86 / pd-mm (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
|---|---|---|---|---|---|---|

### fx-x86 / pd64-ma (5 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| FxApp.exe | os | Unknown/Image | 0/5 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| LibRef.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| LibFrom.dll | os | Unknown/Image | 0/4 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| System.ni.dll | os | Unknown/Image | 0/2656 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |
| mscorlib.ni.dll | os | Unknown/Image | 0/5211 | ok, =truth | ok, =truth | FAIL: no file (see sos-cdb.log) |

### fxmixed-x64 / cdb-ma (3 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |
| MixedLib.dll | os | Unknown/Image | 0/12 | bodies 79/86, =truth | bodies 79/86, =truth | bodies 79/86, =truth |
| MixedLib.dll | os+clr | Unknown/Image | 0/12 | bodies 79/86, =truth | bodies 79/86, =truth | bodies 79/86, =truth |

### fxmixed-x64 / pd-ma (3 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |
| MixedLib.dll | os | Unknown/Image | 0/12 | bodies 79/86, =truth | bodies 79/86, =truth | bodies 79/86, =truth |
| MixedLib.dll | os+clr | Unknown/Image | 0/12 | bodies 79/86, =truth | bodies 79/86, =truth | bodies 79/86, =truth |

### fxmixed-x64 / pd-mm (7 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| FxApp.exe | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibRef.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibFrom.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| module_21ec2050000 | +clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| mscorlib.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Section too small. |
| MixedLib.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |

### fxmixed-x64 / pd-mp (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
|---|---|---|---|---|---|---|

### fxwin-x64 / cdb-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |

### fxwin-x64 / dd-full (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |

### fxwin-x64 / dd-heap (12 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| FxWin.exe | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibRef.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibFrom.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |
| Accessibility.ni.dll | os+clr | Unknown/Image | 0/18 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Windows.Forms.ni.dll | os+clr | Unknown/Image | 0/4351 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Drawing.ni.dll | os+clr | Unknown/Image | 0/501 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Xml.ni.dll | os+clr | Unknown/Image | 0/2220 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Configuration.ni.dll | os+clr | Unknown/Image | 0/307 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Core.ni.dll | os+clr | Unknown/Image | 0/2675 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ni.dll | os+clr | Unknown/Image | 0/3193 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| mscorlib.ni.dll | os+clr | Unknown/Image | 0/5725 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### fxwin-x64 / dd-mini (12 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| FxWin.exe | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is too small. |
| LibRef.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is too small. |
| LibFrom.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| module_204e3d90000 | +clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Accessibility.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Windows.Forms.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Drawing.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Xml.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Configuration.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Core.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| mscorlib.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |

### fxwin-x64 / pd-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |

### fxwin-x64 / pd-mm (12 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| FxWin.exe | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibRef.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibFrom.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| module_1de08630000 | +clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Accessibility.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| System.Windows.Forms.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Drawing.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| System.Xml.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| System.Configuration.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Section too small. |
| System.Core.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| System.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Missing data directory. |
| mscorlib.ni.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Section too small. |

### fxwin-x64 / pd-mp (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
|---|---|---|---|---|---|---|

### web10-x64 / dd-full (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### web10-x64 / dd-heap (105 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreWeb.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.Lightweight.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.ThreadPool.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Overlapped.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.Win32.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Diagnostics.Tracing.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.AspNetCore.Metadata.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |
| System.Runtime.Intrinsics.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Numerics.Vectors.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.AspNetCore.Server.Kestrel.Core.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Server.IIS.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Http.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Hosting.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.WebUtilities.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Http.Results.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.WebSockets.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Http.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Server.Kestrel.Transport.Quic.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Routing.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.DependencyInjection.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Server.Kestrel.Transport.NamedPipes.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Logging.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Validation.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Net.Http.Headers.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Http.Json.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Authorization.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Http.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.HttpOverrides.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Configuration.Binder.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Hosting.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Options.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.FileProviders.Physical.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Logging.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Configuration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Logging.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.DependencyInjection.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Hosting.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Quic.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Http.Features.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Authentication.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Routing.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.AspNetCore.HostFiltering.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.ObjectPool.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Hosting.Server.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Sockets.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Connections.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Server.IISIntegration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.AspNetCore.Server.Kestrel.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.Logging.EventSource.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Logging.Debug.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| System.Text.Json.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Options.ConfigurationExtensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| System.Diagnostics.DiagnosticSource.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Logging.Configuration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.Logging.EventLog.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.Configuration.Json.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Net.NameResolution.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Text.Encodings.Web.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.Numerics.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ObjectModel.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Linq.Expressions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Security.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Http.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.Uri.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Diagnostics.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Configuration.FileExtensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.Extensions.Configuration.CommandLine.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.Concurrent.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.NonGeneric.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Security.Cryptography.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Memory.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.FileProviders.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.Configuration.EnvironmentVariables.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.AspNetCore.Hosting.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Features.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Win32.Registry.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Linq.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.IO.Pipelines.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.Immutable.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.IO.Pipes.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.IO.FileSystem.Watcher.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Security.Claims.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Configuration.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| System.ComponentModel.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.Diagnostics.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### web10-x64 / dd-mini (105 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreWeb.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is too small. |
| System.Reflection.Emit.Lightweight.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.ThreadPool.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Overlapped.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.Win32.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Diagnostics.Tracing.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.AspNetCore.Metadata.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibBytes.dll | +clr | Flat/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Intrinsics.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Numerics.Vectors.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.AspNetCore.Server.Kestrel.Core.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Server.IIS.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Http.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Hosting.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.WebUtilities.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Http.Results.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.WebSockets.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Http.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Server.Kestrel.Transport.Quic.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Routing.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.DependencyInjection.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Server.Kestrel.Transport.NamedPipes.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Logging.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Validation.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Net.Http.Headers.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Http.Json.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Authorization.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Http.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.HttpOverrides.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Configuration.Binder.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Hosting.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Options.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.FileProviders.Physical.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Logging.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Configuration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Logging.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.DependencyInjection.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Hosting.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Quic.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Http.Features.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Authentication.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Routing.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.AspNetCore.HostFiltering.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.ObjectPool.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Hosting.Server.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Sockets.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Connections.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.AspNetCore.Server.IISIntegration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.AspNetCore.Server.Kestrel.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.Logging.EventSource.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Logging.Debug.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| System.Text.Json.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Options.ConfigurationExtensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| System.Diagnostics.DiagnosticSource.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Logging.Configuration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.Logging.EventLog.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.Configuration.Json.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Net.NameResolution.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Text.Encodings.Web.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.Numerics.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ObjectModel.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Linq.Expressions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Security.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Http.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.Uri.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Diagnostics.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Configuration.FileExtensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.Extensions.Configuration.CommandLine.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Net.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.Concurrent.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.NonGeneric.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Security.Cryptography.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Memory.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.FileProviders.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.Configuration.EnvironmentVariables.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.AspNetCore.Hosting.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Features.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Win32.Registry.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Linq.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.IO.Pipelines.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.Immutable.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.IO.Pipes.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.IO.FileSystem.Watcher.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Security.Claims.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Extensions.Configuration.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| System.ComponentModel.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| Microsoft.Extensions.Diagnostics.Abstractions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### web10-x64 / pd-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### win10-x64 / dd-full (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |

### win10-x64 / dd-heap (38 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreWin.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.Win32.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Accessibility.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Numerics.Vectors.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Drawing.Common.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.Windows.GdiPlus.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.Windows.Core.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Windows.Forms.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Windows.Forms.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Drawing.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Win32.SystemEvents.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ObjectModel.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.Uri.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.Concurrent.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.NonGeneric.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Memory.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.TypeConverter.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.Specialized.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Linq.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.EventBasedAsync.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |

### win10-x64 / dd-mini (38 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| CoreWin.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is too small. |
| LibBytes.dll | +clr | Flat/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | - | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibRef.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Emit.ILGeneration.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Reflection.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| LibFrom.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Microsoft.Win32.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Threading.Thread.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| Accessibility.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Runtime.Loader.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Numerics.Vectors.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Text.Encoding.Extensions.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.Drawing.Common.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.Windows.GdiPlus.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.Windows.Core.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Windows.Forms.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Windows.Forms.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Drawing.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| Microsoft.Win32.SystemEvents.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Console.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ObjectModel.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.Uri.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.Concurrent.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.NonGeneric.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Memory.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Diagnostics.Process.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.TypeConverter.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.Specialized.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Linq.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.Primitives.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Threading.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Collections.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Runtime.InteropServices.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.Private.CoreLib.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.EventBasedAsync.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |
| System.Reflection.Emit.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| System.ComponentModel.dll | os+clr | Mapped/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Invalid COR20 header signature. |

### win10-x64 / pd-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Flat/Flat | 0/2 | ok, =truth | - | ok, =truth |



## Admin cases (elevated run, 2026-12-05)

IIS Express 10 (official MSI) and `ngen install` of the fx-x64 app; same columns as above.

| case | dump | MB | CLR | arch | N | dyn | new | legacy | sos | new ms | legacy ms (exit, peak MB) | sos ms |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| fx-ngen-x64 | cdb-ma | 113 | Desktop 4.8.10008.0 | X64 | 7 | 1 | 7/7/7/7 | 6/6/6/6 | 7/7/7/7 | 236 | 503 (0, 227) | 848 |
| fx-ngen-x64 | dd-heap | 40 | Desktop 4.8.10008.0 | X64 | 6 | 1 | 5/5/5/5 | 0/0/0/0 | 6/5/5/5 | 150 | 210 (0, 0) | 1748 |
| iisexpress-fx-x64 | cdb-ma | 362 | Desktop 4.8.10008.0 | X64 | 79 | 2 | 79/79/79/78 | 79/79/79/78 | 79/79/79/78 | 942 | 1990 (0, 432) | 1794 |
| iisexpress-fx-x64 | dd-heap | 207 | Desktop 4.8.10008.0 | X64 | 43 | 2 | 14/14/14/13 | 0/0/0/0 | 43/16/16/15 | 292 | 1194 (0, 35) | 45141 |
| iisexpress-fx-x64 | pd-ma | 362 | Desktop 4.8.10008.0 | X64 | 79 | 2 | 79/79/79/78 | 79/79/79/78 | 79/79/79/78 | 997 | 2056 (0, 416) | 1815 |

### iisexpress-fx-x64 / cdb-ma (3 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| Microsoft.VisualBasic.Activities.Compiler.dll | os | Unknown/Image | 0/933 | bodies 1199/1492, =truth | bodies 1199/1492, =truth | bodies 1199/1492, =truth |
| System.Data.dll | os | Unknown/Image | 0/867 | bodies 13072/13103, =truth | bodies 13072/13103, =truth | bodies 13072/13103, =truth |
| System.Data.ni.dll | os+clr | Unknown/Image | 0/2424 | bodies 13073/13103, DIFF md=True il=False | bodies 13073/13103, DIFF md=True il=False | bodies 13073/13103, DIFF md=True il=False |

### fx-ngen-x64 / cdb-ma (1 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |

### fx-ngen-x64 / dd-heap (6 rows)

| module | lists | layout | missing pages | new | legacy | sos |
|---|---|---|---|---|---|---|
| LibBytes.dll | +clr | Unknown/Flat | 0/2 | ok, =truth | - | ok, =truth |
| LibFrom.dll | os+clr | Unknown/Unknown | 0/0 | FAIL: InvalidDataException: PE header page is not in the dump | FAIL: Exception: Fail to read Memory64ListStream | BAD: BadImageFormatException: Image is either too small or contains an invalid byte offset or count. |
| System.ni.dll | os+clr | Unknown/Image | 0/3193 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| mscorlib.ni.dll | os+clr | Unknown/Image | 0/5725 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| LibRef.ni.dll | os+clr | Unknown/Image | 0/5 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |
| FxApp.ni.exe | os+clr | Unknown/Image | 0/7 | ok, =truth | FAIL: Exception: Fail to read Memory64ListStream | ok, =truth |

### iisexpress-fx-x64 / pd-ma

Same 3 rows as cdb-ma.

### iisexpress-fx-x64 / dd-heap (43 rows)

new extracts the 14 modules whose image pages are in the heap dump (NGEN images and the like); the 29 IL images (System.Web*, bin, App_Code, App_Web_*, App_global.asax) have no header page: new FAIL (header page not in dump), legacy FAIL (no Memory64ListStream), sos BAD except 2 (System.Web, System.EnterpriseServices) that cdb mapped from disk. Full rows: run report.ps1 on the work folder.

