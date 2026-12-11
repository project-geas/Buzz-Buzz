<!-- SPDX-License-Identifier: AGPL-3.0-only -->
# Probe

A development tool that runs the cartridge's own scripts and prints what they say, so that the
port's wording and behaviour can be checked against the installed cartridge instead of guessed.

```sh
dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> run <hex address>...
dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> action <action id>...
dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> allactions
dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> field <hex address>...
```

`run` starts each script at the given 24-bit address and prints the lines it shows. `action`
resolves one entry of the retail's battle action table ($D5:7FE0) the way the battle does, and
`allactions` walks the whole table. `field` runs one of the cartridge's field lines.
