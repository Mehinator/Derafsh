# Third-party notices

## Xray-core

Xray-core (v26.12.22 on Android, v26.10.22 on Windows) from the **patterniha fork** (https://github.com/patterniha/Xray-core), the same core PattN ships:
it keeps unencrypted VLESS/Trojan connections to public addresses working and adds the `dialMode` sockopt.
The build downloads it and checks its SHA-256:

- Windows: `xray.exe`, `geoip.dat`, `geosite.dat` from `Xray-windows-64.zip`, shipped in the app's `Core/` folder.
- Android: the `xray` binary from `Xray-android-arm64-v8a.zip` (64-bit) and from `Xray-linux-arm32-v7a.zip` (32-bit phones; Xray has no 32-bit Android build), shipped inside the APK as `libxray.so`.

Licensed under the Mozilla Public License 2.0; the full license ships with the Windows app as `Core/LICENSE-Xray-core.txt`
and is at https://github.com/patterniha/Xray-core/blob/main/LICENSE. Source code: https://github.com/patterniha/Xray-core

## hev-socks5-tunnel (Android only)

`hev-socks5-tunnel.aar` v2.19.1 by hev (https://github.com/heiher/hev-socks5-tunnel), used to pass the phone's VPN traffic to
Xray. Its Java classes are used as released; its native library is rebuilt by the release workflow from the same source
(tag 2.19.1) for Android 6 (API 21, FORTIFY off), with no code changes. Licensed under the MIT License
(https://github.com/heiher/hev-socks5-tunnel/blob/main/License).

## QRCoder

QRCoder 1.6.0 (https://github.com/Shane32/QRCoder), used to draw QR codes for configs and the subscription link.
Licensed under the MIT License (https://github.com/Shane32/QRCoder/blob/master/LICENSE.txt).

## Mozilla CA certificate bundle (Android 6 and 7)

`Derafsh.Client/Resources/Raw/cacert.pem`, the Mozilla root certificates as published by curl (https://curl.se/docs/caextract.html),
given to Xray on Android 7.0 and older, whose own root certificates are out of date. Licensed under the Mozilla Public License 2.0.

## Iranian IP ranges

`Derafsh.Client/Resources/Raw/iran_ip.txt` (for "Iranian sites without VPN") is the IPv4 `IR` list taken from the `geoip.dat`
that ships with Xray-core (see above), merged into fewer ranges. The list's own data comes from the geoip projects behind that file
and their sources; see https://github.com/v2fly/geoip and https://github.com/Loyalsoldier/geoip for their licenses.

## Vazirmatn font

`Derafsh.Client/Resources/Fonts/Vazirmatn-Regular.ttf`, `Vazirmatn-SemiBold.ttf`, `Vazirmatn-Bold.ttf` — the app's text (Persian) and the wordmark «درفش».
From https://github.com/rastikerdar/vazirmatn (v33.003), licensed under the SIL Open Font License 1.1:

```text
Copyright 2015 The Vazirmatn Project Authors (https://github.com/rastikerdar/vazirmatn)

This Font Software is licensed under the SIL Open Font License, Version 1.1.
This license is copied below, and is also available with a FAQ at:
http://scripts.sil.org/OFL


-----------------------------------------------------------
SIL OPEN FONT LICENSE Version 1.1 - 26 February 2007
-----------------------------------------------------------

PREAMBLE
The goals of the Open Font License (OFL) are to stimulate worldwide
development of collaborative font projects, to support the font creation
efforts of academic and linguistic communities, and to provide a free and
open framework in which fonts may be shared and improved in partnership
with others.

The OFL allows the licensed fonts to be used, studied, modified and
redistributed freely as long as they are not sold by themselves. The
fonts, including any derivative works, can be bundled, embedded, 
redistributed and/or sold with any software provided that any reserved
names are not used by derivative works. The fonts and derivatives,
however, cannot be released under any other type of license. The
requirement for fonts to remain under this license does not apply
to any document created using the fonts or their derivatives.

DEFINITIONS
"Font Software" refers to the set of files released by the Copyright
Holder(s) under this license and clearly marked as such. This may
include source files, build scripts and documentation.

"Reserved Font Name" refers to any names specified as such after the
copyright statement(s).

"Original Version" refers to the collection of Font Software components as
distributed by the Copyright Holder(s).

"Modified Version" refers to any derivative made by adding to, deleting,
or substituting -- in part or in whole -- any of the components of the
Original Version, by changing formats or by porting the Font Software to a
new environment.

"Author" refers to any designer, engineer, programmer, technical
writer or other person who contributed to the Font Software.

PERMISSION & CONDITIONS
Permission is hereby granted, free of charge, to any person obtaining
a copy of the Font Software, to use, study, copy, merge, embed, modify,
redistribute, and sell modified and unmodified copies of the Font
Software, subject to the following conditions:

1) Neither the Font Software nor any of its individual components,
in Original or Modified Versions, may be sold by itself.

2) Original or Modified Versions of the Font Software may be bundled,
redistributed and/or sold with any software, provided that each copy
contains the above copyright notice and this license. These can be
included either as stand-alone text files, human-readable headers or
in the appropriate machine-readable metadata fields within text or
binary files as long as those fields can be easily viewed by the user.

3) No Modified Version of the Font Software may use the Reserved Font
Name(s) unless explicit written permission is granted by the corresponding
Copyright Holder. This restriction only applies to the primary font name as
presented to the users.

4) The name(s) of the Copyright Holder(s) or the Author(s) of the Font
Software shall not be used to promote, endorse or advertise any
Modified Version, except to acknowledge the contribution(s) of the
Copyright Holder(s) and the Author(s) or with their explicit written
permission.

5) The Font Software, modified or unmodified, in part or in whole,
must be distributed entirely under this license, and must not be
distributed under any other license. The requirement for fonts to
remain under this license does not apply to any document created
using the Font Software.

TERMINATION
This license becomes null and void if any of the above conditions are
not met.

DISCLAIMER
THE FONT SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO ANY WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT
OF COPYRIGHT, PATENT, TRADEMARK, OR OTHER RIGHT. IN NO EVENT SHALL THE
COPYRIGHT HOLDER BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
INCLUDING ANY GENERAL, SPECIAL, INDIRECT, INCIDENTAL, OR CONSEQUENTIAL
DAMAGES, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF THE USE OR INABILITY TO USE THE FONT SOFTWARE OR FROM
OTHER DEALINGS IN THE FONT SOFTWARE.
```

## Katibeh

[Katibeh Regular](https://github.com/google/fonts/tree/main/ofl/katibeh) by KB Studio is distributed under the SIL Open Font License 1.1.
The app includes the [copyright and license](Derafsh.Client/Resources/Raw/katibeh_ofl.txt).

## Sahel

[Sahel](https://github.com/rastikerdar/sahel-font) by Saber Rastikerdar is distributed under the SIL Open Font License 1.1.
The app includes the [copyright and license](Derafsh.Client/Resources/Raw/sahel_license.txt).

## TCB

The server script behind "سرور شخصی من" (`Derafsh.Client/Resources/Raw/own_server.js`) is from [TCB](https://github.com/4n0nymou3/tcb),
with our change to how it picks a relay.

```
MIT License

Copyright (c) 2026 Anonymous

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
