<div align="center">

# 🌐 Klyra Spartan

**The classic Windows 10 Fluent Design browser experience — reborn with modern WebView2.**  
*A experiência clássica de navegador Fluent Design do Windows 10 — renascida com o motor moderno WebView2.*

[![License: MIT](https://img.shields.io/badge/License-MIT-0078D7.svg?style=flat-square)](LICENSE)
[![Platform: Windows 10 / 11](https://img.shields.io/badge/Platform-Windows_10_%7C_11_(x64)-0078D7?style=flat-square)](#installation)
[![Framework: UWP + WinUI 2](https://img.shields.io/badge/UI-UWP_%2B_WinUI_2.8-00A4EF?style=flat-square)](#key-features)
[![Engine: WebView2](https://img.shields.io/badge/Engine-Chromium_WebView2-2B2B2B?style=flat-square)](#key-features)

[🇺🇸 English](#-english) • [🇧🇷 Português](#-português) • [📥 Download Latest Release](https://github.com/Klyra-Ecosystem/KlyraSpartan/releases/latest) • [🔒 Privacy Policy](https://klyra-account-sync.azureoptimizer.workers.dev/privacy)

</div>

---

## 🇺🇸 English

**Klyra Spartan** is an open-source UWP web browser built natively for Windows 10 and Windows 11. Inspired by the iconic minimalism, speed, and clean Fluent Design of the classic *Project Spartan / Edge Legacy* era, it combines authentic native XAML controls (`AcrylicBrush`, `Reveal Highlight`, and classic sharp geometry) with the full power and compatibility of Microsoft's modern **Chromium WebView2** engine.

### ✨ Key Features
- **Authentic Windows 10 Fluent UI:** Extended acrylic title bar, classic tab geometry, native context menus, custom offline/error pages, and Light/Dark theme support.
- **Set Tabs Aside:** Group and save your current browsing session with one click to restore later, keeping your workspace clean.
- **High-Capacity Tab Strip & Memory Hover Cards:** Smooth tab animations, horizontal scrolling for hundreds of open tabs, active-only close buttons to prevent misclicks, recently closed tabs menu (`Ctrl+Shift+T`), and live RAM usage (MB) on 2-second tab hover.
- **Integrated Hub:** Native sliding side panel for Favorites, Reading List, History, and Downloads (with classic bottom confirmation bar).
- **Klyra Account & Klyra Sync (Optional):** End-to-end cloud synchronization for Favorites, Set-Aside Tabs, History, Autofill, Settings, and Profile Picture, protected with PBKDF2-SHA256 hashing and optional Email 2FA.
- **Multi-Language Support:** Built-in real-time localization in **English**, **Portuguese (pt-BR)**, and **Spanish (es)**, with automatic Windows language detection.
- **Built-in Updater:** Automatic and manual update checks directly via GitHub Releases.

### 📥 Installation
1. Go to the [**Releases**](https://github.com) page.
2. Download and run **`KlyraSpartanSetup_vX.X.X.X.exe`**.
3. The installer will automatically verify the Microsoft WebView2 Runtime, register the package certificate, and install Klyra Spartan on your system.

### 🛠️ Building from Source
1. Install **Visual Studio 2022/2026** with the **Universal Windows Platform (UWP) development** workload (Windows 10 SDK `10.0.19041.0` or higher).
2. Clone this repository:
   ```bash
   git clone https://github.com/Klyra-Ecosystem/KlyraSpartan
   ```
3. Open the `.sln` file in Visual Studio, restore NuGet packages (`Microsoft.UI.Xaml 2.8.x`), select **`x64`** and run (`F5`).

---

## 🇧🇷 Português

O **Klyra Spartan** é um navegador web UWP de código aberto construído nativamente para Windows 10 e Windows 11. Inspirado no minimalismo, leveza e no Fluent Design clássico da era *Project Spartan / Edge Legacy*, ele une controles XAML 100% nativos (transparência *Acrylic*, *Reveal Highlight* e cantos clássicos) com toda a velocidade e compatibilidade web moderna do motor **Chromium WebView2**.

### ✨ Recursos Principais
- **Interface Fluent Clássica do Windows 10:** Barra de título em acrílico, abas clássicas, menus nativos, páginas de erro próprias e suporte a Tema Claro/Escuro.
- **Separar Guias para Depois:** Salve todas as abas abertas em um grupo com 1 clique para limpar sua área de trabalho e restaurar quando quiser.
- **Suporte a Centenas de Abas + Uso de Memória:** Animações suaves no botão `+`, rolagem horizontal para uso intenso, botão `X` exclusivo na aba ativa (evitando cliques acidentais), menu de guias recém-fechadas (`Ctrl+Shift+T`) e indicador de consumo de RAM (MB) ao parar o mouse por 2 segundos na guia.
- **Hub Lateral Integrado:** Favoritos, Lista de Leitura, Histórico e Downloads com a barra inferior clássica de confirmação.
- **Klyra Account & Klyra Sync (Opcional):** Sincronize Favoritos, Guias Separadas, Histórico, Preenchimento Automático, Configurações e Foto de Perfil na nuvem, com suporte a Verificação em Duas Etapas (2FA) por e-mail.
- **Multi-idioma em Tempo Real:** Interface disponível em **Português (Brasil)**, **Inglês** e **Espanhol**.
- **Atualizações Integradas:** Verificação automática e manual de novas versões diretamente pelas Releases do GitHub.

### 📥 Como Instalar
1. Acesse a aba [**Releases**](https://github.com).
2. Baixe e execute o instalador **`KlyraSpartanSetup_vX.X.X.X.exe`**.
3. O instalador configura automaticamente as dependências UWP, o certificado do pacote e instala o Klyra Spartan no Menu Iniciar.

---

## 🔒 Privacy & Legal / Privacidade e Termos
- **Privacy Policy / Política de Privacidade:** https://klyra-account-sync.azureoptimizer.workers.dev/privacy
- **Terms of Use / Termos de Uso:** https://klyra-account-sync.azureoptimizer.workers.dev/terms
- *Disclaimer:* Klyra Spartan is an independent open-source project and is not affiliated with, endorsed by, or sponsored by Microsoft Corporation.

## 📄 License / Licença
Distributed under the **MIT License**. See [`LICENSE`](LICENSE) for full details.  
Distribuído sob a **Licença MIT**. Veja o arquivo [`LICENSE`](LICENSE) para mais detalhes.
