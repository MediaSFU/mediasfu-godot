// Toolchain paths shared by the test scripts. Override with GODOT (the console editor binary) and DOTNET_ROOT.
'use strict';
const path = require('path');
const ROOT = path.resolve(__dirname, '..');
const TOOLS = process.env.MEDIASFU_GODOT_TOOLS || path.resolve(ROOT, '..', 'mediasfu-godot-proof', '.tools');
const GODOT = process.env.GODOT || path.join(TOOLS, 'godot', 'Godot_v4.7.2-stable_mono_win64', 'Godot_v4.7.2-stable_mono_win64_console.exe');
const DOTNET_ROOT = process.env.DOTNET_ROOT || path.join(TOOLS, 'dotnet');
const env = {
  ...process.env,
  DOTNET_ROOT,
  PATH: DOTNET_ROOT + path.delimiter + process.env.PATH,
  DOTNET_CLI_TELEMETRY_OPTOUT: '1',
  DOTNET_NOLOGO: '1',
};
module.exports = { ROOT, TOOLS, GODOT, DOTNET_ROOT, env };
