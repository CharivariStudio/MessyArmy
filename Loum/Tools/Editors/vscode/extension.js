// Starts Loum's language server (decision 81) for the YAML under the data folder: the game's
// program as every build publishes it, self-contained, in artifacts/server/<platform>/ (decisions
// 232 and 233), run from the workspace root with `serve <data folder>`, so the program's assets
// root (Messy/Art) resolves as it does for `check`. A server older than the code says so in each
// data file; a missing one is said here: build the repo.
'use strict';

const fs = require('fs');
const path = require('path');
const vscode = require('vscode');
const { LanguageClient } = require('vscode-languageclient/node');

let client;
let output;

// The .NET platform this machine builds for, as the publish names its folder.
function platform() {
  const os = { win32: 'win', darwin: 'osx', linux: 'linux' }[process.platform] ?? process.platform;
  const arch = { x64: 'x64', arm64: 'arm64', ia32: 'x86' }[process.arch] ?? process.arch;
  return `${os}-${arch}`;
}

/** @param {vscode.ExtensionContext} context */
async function activate(context) {
  // First, so it's there when the server isn't yet: built after this window opened, it's started by
  // this command rather than a reload.
  context.subscriptions.push(
    vscode.commands.registerCommand('loum.restart', () => (client ? client.restart() : start(context)))
  );
  await start(context);
}

/** @param {vscode.ExtensionContext} context */
async function start(context) {
  const workspace = vscode.workspace.workspaceFolders?.[0];
  if (!workspace) return;
  const root = workspace.uri.fsPath;
  const config = vscode.workspace.getConfiguration('loum');
  const data = config.get('dataFolder', 'Messy/Data').replace(/\\/g, '/').replace(/\/$/, '');
  const program = config.get('program', 'Messy.Cli') + (process.platform === 'win32' ? '.exe' : '');
  // This machine's platform as the publish names it; else the only one published (a platform
  // named otherwise by the SDK, an emulated editor).
  const published = path.join(root, 'artifacts', 'server');
  let folder = platform();
  if (!fs.existsSync(path.join(published, folder, program))) {
    const folders = fs.existsSync(published)
      ? fs.readdirSync(published).filter((f) => fs.existsSync(path.join(published, f, program)))
      : [];
    if (folders.length === 1) folder = folders[0];
  }
  const server = path.join(published, folder, program);
  if (!output) {
    output = vscode.window.createOutputChannel('Loum game data');
    context.subscriptions.push(output);
  }

  if (!fs.existsSync(server)) {
    vscode.window.showErrorMessage(`Loum: no language server at ${server}: run \`dotnet build\` in the repo, then restart.`);
    return;
  }
  output.appendLine(`Starting ${server}`);
  const serverOptions = { command: server, args: ['serve', data], options: { cwd: root } };
  const clientOptions = {
    documentSelector: [{ scheme: 'file', pattern: `${root.replace(/\\/g, '/')}/${data}/**/*.yaml` }],
    outputChannel: output,
  };
  const starting = new LanguageClient('loum', 'Loum game data', serverOptions, clientOptions);
  await starting.start();
  client = starting;
}

function deactivate() {
  return client ? client.stop() : undefined;
}

module.exports = { activate, deactivate };
