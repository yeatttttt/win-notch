# Проверка лицензий релизного пакета WinNotch

Проверено 29.12.2026 по исходникам, локальному кэшу пакетов и уже собранному Release на базе `47b77030` / `e0c14a7`. Проверка является технической сверкой, не юридическим заключением. Новые бинарники, модели и дистрибутивы не скачивались и не распространялись.

## Текущие файлы и разрешения

| Компонент | Сверка | Статус перед коммерческим релизом |
| --- | --- | --- |
| NAudio.Core, NAudio.Wasapi 2.3.0 | Оба nuspec: MIT, copyright c Mark Heath 2026, одинаковый source commit `c89fee940ee6f8d7374d18714a6b85d8b7a18ab0`. Его [license.txt](https://github.com/naudio/NAudio/blob/c89fee940ee6f8d7374d18714a6b85d8b7a18ab0/license.txt) содержит Copyright 2020 Mark Heath. | Оба факта и исходный MIT-текст в `src/NOTICE.txt`. |
| Sony MDR protocol references | [xm6-control](https://github.com/ruimartins23/xm6-control/blob/main/LICENSE), [sony-xm6-web](https://github.com/andersnsouza/sony-xm6-web/blob/main/LICENSE), [SonyHeadphonesClient](https://github.com/mos9527/SonyHeadphonesClient/blob/master/LICENSE): MIT. Последний содержит оригинальный notice 2020 с пятью авторами и другими contributors; предыдущая атрибуция 2026 была неверной. | Все три полных исходных MIT-текста в `src/NOTICE.txt`, без утверждения о лицензии Sony SDK, логотипа или endorsement. Референсы не были закреплены по коммитам; сохранены хеши прочитанных текстов. |
| ZXing.Net 0.16.11, Montserrat | Существующие `ZXING-LICENSE.txt` и `MONTSERRAT-OFL.txt` сохранены. | Не изменены. |
| .NET Core и Windows Desktop Runtime 10.0.16 | Локальные MIT license-файлы совпадают по нормализованному тексту (наполнение одинаково, отличаются байты/переводы строк). Core pack содержит LICENSE.TXT и THIRD-PARTY-NOTICES.TXT; Desktop pack содержит LICENSE, отдельного TPN в нём нет. | `CopyRuntimeNotices` собирает Core license/TPN. Отдельные [WPF](https://github.com/dotnet/wpf/blob/v10.0.16/THIRD-PARTY-NOTICES.TXT) и [WinForms](https://github.com/dotnet/winforms/blob/v10.0.16/THIRD-PARTY-NOTICES.TXT) source notices добавлены в уже упаковываемый NOTICE (включая zlib/Json.NET/Ookii; Core TPN не содержит Ookii). При обновлении runtime сверять эти тексты с точной новой версией. |
| .NET runtime Windows-specific | [Windows license information](https://github.com/dotnet/core/blob/main/license-information-windows.md) и [asset licensing model](https://github.com/dotnet/runtime/blob/main/docs/project/licensing-assets.md) указывают, что single-file runtime/coreclr.dll, PresentationNative_cor3.dll, vcruntime140_cor3.dll, wpfgfx_cor3.dll и соответствующие DiaSymReader native binaries лицензируются по [.NET Library License](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm), даже если NuGet содержит MIT-файл. | **Условно разрешено** распространять object code в составе приложения, не отдельно. Нужны условия для покупателей и дистрибьюторов, соблюдение indemnity/notices/trademark/export/privacy. Отдельный release blocker: действующая EULA/путь согласия, не просто NOTICE. |
| Microsoft.Windows.SDK.NET.Ref 10.0.22621.57 | Локальный nuspec требует принятия [WinSDKLicenseURL](https://aka.ms/WinSDKLicenseURL), `data/RuntimeList.xml` и сборочный `WinNotch.deps.json` подтверждают два DLL из lib/net8.0. [Официальный REDIST.TXT](https://learn.microsoft.com/en-us/legal/windows-sdk/redist#microsoftwindowssdknetref) от 21.10.2024 прямо перечисляет Microsoft.Windows.SDK.NET.dll и WinRT.Runtime.dll (net8.0) и допускает неизменённое распространение в программе для WinRT API. В дополнение к SDK terms есть [точный CsWinRT 2.2.0 MIT license](https://www.nuget.org/packages/Microsoft.Windows.CsWinRT/2.2.0/License). | **Условно разрешено**, не blanket MIT и не самостоятельная поставка SDK. Точные исходные DLL и unbundled Release байт-в-байт совпадают. Требования [Windows SDK License](https://learn.microsoft.com/en-us/legal/windows-sdk/license) для validly licensed copy, app functionality, public copyright notice, downstream agreement, indemnity/no false endorsement/export/privacy применимы. Условия/принятие и final bundle provenance остаются релизными проверками. |
| D3DCompiler_47_cor3.dll | Windows license info прямо указывает SDK license; Windows SDK REDIST `Redist/D3D/x64/d3dcompiler_47.dll` разрешает Classic Windows apps. [WPF exact version redistribution documentation](https://github.com/dotnet/wpf/blob/v10.0.16/Documentation/redistributables.md) описывает имя-алиас `d3dcompiler_47_cor3.dll`; локальный файл имеет OriginalFilename=d3dcompiler_47.dll. | **Условно разрешено** с WPF/Classic app, не как самостоятельная DLL и не как Universal Windows App по этому списку. |
| Голосовой helper и модели | Существующие GPL label, pin TinyASR, source archive links, model download и лицензии не менялись. | Отдельный коммерческий blocker до решения прав на worker и согласованной миграции pin/weights; не утверждать снятие GPL для старых дистрибуций. |

SDK package-license URL разрешился в [sdk_license.rtf](https://download.microsoft.com/download/0/F/F/0FF2B061-47DD-4F55-89B6-FD1D8C44F14D/sdk_license.rtf) (HTTP 200, 246945 bytes, SHA-256 `DD07EB178E00C6BBA4148457FC00FF77CD4887EB521D504186FE59C9EC8BBE62`). Проверены RTF, REDIST.TXT и ссылка с ID 524842. REDIST опубликован как действующий перечень Microsoft. Старые ответы на GitHub/Q&A до обновления перечня не являются лицензией и не опровергают этот официальный раздел.

## Проверенные локальные хеши и состав

| Файл | SHA-256 | Примечание |
| --- | --- | --- |
| Microsoft.Windows.SDK.NET.dll | `2891AEE0893BC66CA2D9D781F1EA84017BBB7D80700E31FB6E8C0BC48490FA09` | Package lib/net8.0 и unbundled Release одинаковы. Assembly 10.0.22621.38, file 10.0.22621.55. |
| WinRT.Runtime.dll | `BCF3A14E8712A90837FC5C0D8C8A24696AF2BD7F74E9767597EC81EDEDFB23DB` | Package lib/net8.0 и unbundled Release одинаковы. Assembly 2.2.0.0, file 2.2.0.48161. |
| D3DCompiler_47_cor3.dll | `A05F99734F7C4822FEFC12B367AF21FD0976ED6608752FB1E1E80B6ECE7ECBBB` | Desktop pack 10.0.16, original filename d3dcompiler_47.dll, version 10.0.26100.7705. |
| Core LICENSE.TXT | `D7A68596AB69B06F51CA278A6545148E4269A9381C26D597C13DF5D88E08CF5B` | Local 10.0.16. |
| Core THIRD-PARTY-NOTICES.TXT | `30223B42688D7BD349B4DCF0008EE14B4F2364A6A7FC504EE2E4276F873C7E20` | Local 10.0.16, 83209 bytes. |
| Desktop LICENSE | `A89886665765362EB77E0F8E26602C924520041D1711B2EEDC136434FE4D01AB` | Local 10.0.16, license text whitespace-normalized identical to Core. |

Пакетная схема остаётся прежней: EXE + NOTICE.txt + DOTNET-LICENSE.txt + DOTNET-NOTICES.txt + ZXING-LICENSE.txt + TINYASR-LICENSE.txt + MONTSERRAT-OFL.txt. `build.ps1`, WiX manifest и portable verifier уже перечисляют все семь. Основные DLL попадают в single-file; сверка unbundled Release не заменяет проверку фактического финального MSI/ZIP.

## До публичного платного выпуска

1. Утвердить юридически корректные условия продукта и их принятие пользователем для MSI и portable. Проверить, как доставить обязательные действующие .NET Library и Windows SDK terms в пакете/лицензионном пути: сейчас есть ссылки, но нет доказанного механизма принятия и полного комплекта Microsoft Windows-specific terms. NOTICE информирует, но не доказывает согласие. Проверить требования к экспорту, privacy/diagnostics и торговым маркам.
2. Проверить точный release binary/package SBOM, сохранив неизменность SDK DLL и применимые notices, фактическую версию Windows Desktop runtime через build output и полный комплект семи файлов. Не распространять неподтверждённое.
3. Отдельно решить GPL worker и модели, коммерческое право погодного API, источник собственных assets и лицензии будущих интеграций. Эти вопросы не закрыты этим коммитом.
4. Локальные тесты и репозитории не создают юридической гарантии. Перед продажей нужна проверка действующих условий владельцем/компетентным специалистом.

## Точные прочитанные исходные notice-файлы

SHA-256 сырых текстовых ответов; в упаковываемом NOTICE текст сохранён с нормализованными переводами строк, удалёнными хвостовыми пробелами и разделителями, без изменения условий. Тексты Sony/CsWinRT получены с указанных публичных веток, не выдаются за доказательство оригинального коммита заимствования.

| Источник | Bytes | SHA-256 |
| --- | ---: | --- |
| [NAudio.Core and NAudio.Wasapi 2.3.0 (MIT)](https://raw.githubusercontent.com/naudio/NAudio/c89fee940ee6f8d7374d18714a6b85d8b7a18ab0/license.txt) | 1059 | `303E01786B271EB464B3F43D18A375F2F17D37BC708A37C2FDF45B289FB5BFAA` |
| [Sony protocol reference: xm6-control (MIT)](https://raw.githubusercontent.com/ruimartins23/xm6-control/main/LICENSE) | 1068 | `8AB513EF4C6B1A61680BC18C9C18443F8F3D7FFA19FFD88D869ABFFB3405248A` |
| [Sony protocol reference: sony-xm6-web (MIT)](https://raw.githubusercontent.com/andersnsouza/sony-xm6-web/main/LICENSE) | 1071 | `A0D6E985E8754C4637A50D4FF405A1E5768A8ED4A57016EE92AF3301831203B3` |
| [Sony protocol reference: SonyHeadphonesClient (MIT)](https://raw.githubusercontent.com/mos9527/SonyHeadphonesClient/master/LICENSE) | 1136 | `0B3DB3E11DB69B6D0DE551CB7D9A56CC65BE7F8FD912BCF6BAE61BA57DF36C34` |
| [C#/WinRT source license (MIT; SDK package redistribution terms also apply)](https://raw.githubusercontent.com/microsoft/CsWinRT/master/LICENSE) | 1162 | `9906940F61B1F0B533FA7D99BAF55178B2808FBE113EA51DFBFAD8572CCD5F2B` |
| [WPF 10.0.16 third-party notices](https://raw.githubusercontent.com/dotnet/wpf/v10.0.16/THIRD-PARTY-NOTICES.TXT) | 2703 | `D23DBA2FEE20C6B59D8F7088EE9ED372459C952A319B7CA90F3EEC370CC76EB9` |
| [Windows Forms 10.0.16 third-party notices](https://raw.githubusercontent.com/dotnet/winforms/v10.0.16/THIRD-PARTY-NOTICES.TXT) | 1966 | `5A412B38EFAE0B162DC0893B319023F4CD14A8985A0F9F9AE01AC052B37A36EB` |

## Candidate Microsoft redistributable acceptance

The MSI uses WiX 4.0.6 and its matching pinned UI extension (official NuGet 4.0.6 package SHA256 E92C4DDAC5D17F5360291AB856C676E19FD92AF14DAFFB5D5D4B8E1E9C716B47; catalog SHA512 AE53E07+cNPMpSu3wxWBDrZztEIGx62dVOZNkcSlRSsyTRBl45qpWHqQjtANDMSKvLkiMc9D5Fpu4hm7oM1jNA==). The displayed, versioned Microsoft-only agreement is generated directly from the block inside the existing packaged NOTICE.txt; no eighth ZIP file is introduced. The agreement directs users to the applicable official Microsoft terms and does not change independent GPL or OSS rights.

For a new unattended installation, obtain genuine agreement to that exact notice version and applicable Microsoft terms from the user or distributor first. Only then pass `WINNOTCH_MS_TERMS_ACCEPTED=WN-MS-REDIST-2027-01-01-v1` to msiexec; never auto-fill this property. Missing/wrong versions are blocked in silent/basic mode. Full UI presents the terms with WiX's mandatory acceptance checkbox. Uninstall/maintenance of an existing product remains available. Administrative extraction is not an installation or evidence of acceptance.

The candidate updater opens full installer UI instead of passing silent acceptance. Older installed versions still have the old silent updater; install the new MSI manually through its full UI once, rather than relying on the old updater. A cancellation or failure does not signify acceptance. Portable users must read the same NOTICE.txt block and applicable official terms before use; GitHub ZIP downloads/extraction cannot prove end-user agreement or distributor agreement.

This technical mechanism does not establish legal compliance. Official terms are linked, not represented by the scope statement alone. Before a public binary release, verify actual end-user/distributor agreement sufficiency, Microsoft redistributable scope, valid copyright notice, indemnity, export/privacy and GPL compatibility, exact payload notices and source obligations. Do not enable the binary-distribution approval variable on the basis of this candidate alone.
