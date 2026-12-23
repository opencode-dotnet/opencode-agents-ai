# A copy of the plugin that an application has installed in a project stays as it is, and a server that has it does not take another one of the
# same version. So a released change of the plugin needs a new version.
param([Parameter(Mandatory)][string]$Published, [Parameter(Mandatory)][string]$New)

$ErrorActionPreference = 'Stop'

function Get-PluginVersion([string]$Path) {
  $found = @(Select-String -Path $Path -Pattern '^const VERSION = "([^"]+)"$')
  if ($found.Count -ne 1) { throw "$Path does not name its version once." }
  $found[0].Matches[0].Groups[1].Value
}

$old = Get-PluginVersion $Published
$version = Get-PluginVersion $New
if ((Get-FileHash $Published).Hash -eq (Get-FileHash $New).Hash) { "The plugin is the published one, version $version." }
elseif ($old -cne $version) { "The plugin has changed, from version $old to $version." }
else { throw "The plugin has changed since the last published package and still has the version $version. Raise it in opencode-plugin/index.ts and in BridgeProtocol.Version." }
