# Falso positivo do Kaspersky: dados para o envio (NÃO enviado)

- **Arquivo:** GameSirMacros-Setup-2.5.1.exe (179.701.202 bytes)
- **MD5:** a2c0cfebf846f3e2800ec0ebd6e74114
- **SHA-256:** e388d923f918617f7e6edb190a18344d14744c06dc3feed918fe6856c5424726
- **Detecção:** PDM:Trojan.Win32.Generic (System Watcher, comportamental)
- **Origem:** https://github.com/luismarcondesmed-art/gamesir-macros/releases/tag/v2.5.1
  - Repositório privado. Se o analista precisar do código, envie o arquivo em vez do link.
- **Hashes conferidos:** são idênticos no build local, no anexo da release e na cópia baixada.

## Onde enviar

Há dois caminhos. Os dois exigem enviar o arquivo à Kaspersky, então só faço isso com sua autorização.

- **OpenTip:** https://opentip.kaspersky.com/
  - Para consultar ou enviar o arquivo.
  - Mostra o veredito atual do hash.
- **Kaspersky Threat Intelligence Portal / Virus Desk:** https://virusdesk.kaspersky.com/
  - Opção "I think this file is clean (false positive)".
  - Anexe o .exe e o texto abaixo.

## Texto sugerido (inglês)

> GameSir Macros is an open utility that maps the back paddles of a GameSir G7 Pro controller to macros through ViGEmBus. The installer is a self-contained .NET 8 single-file app that copies itself to Program Files. It registers a "GameSir Macros Helper" Windows service, which toggles HidHide cloaking only while macros are enabled. It also adds an optional autostart entry and uses a low-level keyboard hook for user-defined hotkeys. No network code runs during installation. Driver installers (ViGEmBus/HidHide, official Nefarius GitHub releases) are downloaded only when the user confirms inside the app. Behavioural detection PDM:Trojan.Win32.Generic appears to be a false positive.
