# eXclaude code

Work with Claude Code without leaving Visual Studio. Ask about your code, review every edit before it happens, and hand over errors, failing tests and commits from the windows where you find them.

> **Unofficial extension.** It is only an interface for Claude Code, and is not made, endorsed or supported by Anthropic. See [About Claude and Anthropic](#about-claude-and-anthropic).

## What you can do

**Chat next to your code**
- Ask questions, request changes, and mention files with `@`. The open file or your selection goes along with the message; one click leaves it out.
- Choose how much happens without asking: *Ask before edits*, *Edit automatically*, *Plan mode* or *Auto mode*.
- Compare an edit with the original before you allow it, and see every file that changed in the conversation.
- Switch the model and the effort, resume past conversations, and bookmark replies.
- Open your sessions from claude.ai/code and continue them here.
- Follow the agents that Claude starts on an agent map.

**Start from where you are**

| In | You can |
| --- | --- |
| Editor (right-click) | Explain, review or optimize code, generate comments or tests |
| Underlined problems | Get help from the light bulb or the tooltip |
| Error List | Explain or fix an error |
| Output window | Explain the output |
| Debugger | Ask about a variable, or analyze the call stack |
| Test Explorer | Explain or debug a failing test |
| Git Changes | Write a commit message, or review your changes |
| Git commit list | Review a commit, or add it to the chat |

## Get started

1. Install the extension and restart Visual Studio.
2. Open a solution or folder, then choose **Tools > eXclaude code**.
3. Confirm that you trust the folder, and sign in.

## Requirements

- Visual Studio 2022 version 17.14 or later, or Visual Studio 2026, on 64-bit (x64) Windows
- A Claude subscription, an Anthropic Console account, or a supported third-party provider. Usage is billed by, or counts toward the limits of, that account.

Claude Code is included in the package, so the download is large.

## Your code and your data

- The extension has no server and no telemetry of its own. Claude Code sends your messages, and the code it needs to answer them, to Anthropic or to the provider you set up. Their terms and privacy policies apply.
- **Write commit message** sends your staged changes or, if nothing is staged, all your changes, along with recent commit messages.
- Claude Code can edit files and run commands. Folders can also contain settings that start programs, so the extension asks whether you trust a folder before it works there.
- Bookmarks and the list of trusted folders stay on your computer, in `%LocalAppData%\StudioBridge`.

## About Claude and Anthropic

- **Only an interface.** This extension adds windows, menus and buttons to Visual Studio. It has no AI model or AI service of its own: every answer and every edit comes from Claude, through Claude Code.
- **Nothing is changed.** The included Claude Code is the original program, signed by Anthropic. The extension starts it and shows what it reports. It does not modify the program or the Claude service.
- **No rights claimed.** Claude, Claude Code and their names belong to Anthropic PBC. The author of this extension claims no rights in them.
- **Your account, your agreement.** You use Claude with your own account, under the terms of Anthropic or of your provider. The extension is free, and its author does not sell or resell access to Claude.

## Help

Report problems and ideas on [GitHub](https://github.com/porya1ras/eXclaude-code/issues).

The extension is open source under the MIT license. The license does not cover the included Claude Code: © Anthropic PBC, all rights reserved, use is subject to Anthropic's [Commercial Terms of Service](https://www.anthropic.com/legal/commercial-terms).
