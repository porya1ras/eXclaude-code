# eXclaude code

An unofficial Visual Studio extension that runs Claude Code in a tool window. It is not made, endorsed or supported by Anthropic.

The extension is only an interface. It has no AI model or service of its own, runs the original Claude Code without changing it, and claims no rights in Claude, Claude Code or their names, which belong to Anthropic PBC.

What it does, what it needs and what happens with your data: [marketplace/overview.md](marketplace/overview.md). What is new: [CHANGELOG.md](CHANGELOG.md).

## Build

You need Windows, Visual Studio 2022 (17.14) or later or its Build Tools, and the .NET SDK.

1. Claude Code is not in this repository. Unpack the Claude Code extension for VS Code (Windows x64) so that its `extension` folder is next to the repository folder. The build takes `extension\resources\native-binary\claude.exe` from there, and stops if its signature is not valid.
2. Run `powershell -ExecutionPolicy Bypass -File build.ps1`.

The result is `bin\Release\net48\eXclaude code.vsix`.

## Publish

1. Raise the version in `source.extension.vsixmanifest` and `StudioBridge.csproj`, and describe the changes in `CHANGELOG.md`.
2. Build, install the VSIX, and try it in Visual Studio.
3. In `marketplace\publish.json`, `publisher` must be the ID of your publisher on the [Visual Studio Marketplace](https://marketplace.visualstudio.com/manage). While `private` is `true`, the extension is uploaded as a private one. Set it to `false` to publish it for everyone.
4. Upload it from a Developer PowerShell for Visual Studio that has the extension development workload:

   ```powershell
   & "$env:VSINSTALLDIR\VSSDK\VisualStudioIntegration\Tools\Bin\VsixPublisher.exe" publish `
       -payload "bin\Release\net48\eXclaude code.vsix" `
       -publishManifest "marketplace\publish.json" `
       -personalAccessToken $env:MARKETPLACE_TOKEN
   ```

   Keep the access token out of the repository.

## License

[MIT](LICENSE.txt). It does not cover Claude Code, which belongs to Anthropic.
