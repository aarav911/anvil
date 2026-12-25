# Anvil

> **anvil** *(noun)* — Where fire meets force: a steadfast block that turns raw metal into enduring tools. Here, the forge where raw ideas are shaped into C++ libraries built to outlast the project that inspired them.

Anvil is a local CLI for creating, versioning, and reusing C++ source libraries. It does not publish packages or require a particular build system.

## Install and build

Requires the .NET 8 runtime to run and the .NET 8 SDK to build:

```powershell
dotnet publish .\src\Anvil\Anvil.csproj -c Release -r win-x64 --self-contained false -o C:\Users\aarav\cli-utils
```

This produces `anvil.exe` in the requested CLI directory. Run `anvil --help` or `anvil help COMMAND` for complete built-in documentation.

## First-time setup

The default library repository is `%USERPROFILE%\dev\libraries\cpp`. The editor defaults to `code`; the compiler defaults to `g++`.

```powershell
anvil config root C:\Users\aarav\dev\libraries\cpp
anvil config editor code
anvil config compiler g++
anvil config show
anvil doctor
```

Settings are stored in `%APPDATA%\anvil\config.json`. Existing `%APPDATA%\cpp-lib\config.json` settings are copied to the new location automatically when Anvil starts if the new config does not exist. `ANVIL_CONFIG` selects an alternate config file; the old `CPP_LIB_CONFIG` environment variable remains supported.

## Typical workflow

```powershell
anvil create AaravMath
anvil open AaravMath
anvil release AaravMath 1.0.0

cd C:\path\to\your\project
anvil init
anvil include AaravMath
anvil sources
anvil build
```

Always run `anvil init` in a project before `anvil include`. Project commands find `anvil-project.json` in the current directory or a parent directory.

## Built-in help and diagnostics

```powershell
anvil --help
anvil --version
anvil create --help
anvil help include
anvil help troubleshooting
anvil doctor
```

Each command supports `COMMAND --help`; help includes syntax, behavior, examples, and common errors. `doctor` checks the active settings, central repository, project manifest, and compiler. Troubleshooting covers common linker, include-path, setup, and release-integrity errors.

## Command reference

### Central library repository

```text
anvil create NAME [--description TEXT]
anvil open NAME
anvil release NAME MAJOR.MINOR.PATCH
anvil list
anvil available
anvil info NAME
anvil manual NAME
anvil delete NAME
```

Libraries live at `<repository>/<name>/development`; immutable local releases live at `<repository>/<name>/releases/<version>`. Releases use strict numeric semantic versions, SHA-256 file hashes, and read-only files. An existing version is never overwritten.

`delete` permanently removes the library and all of its releases from the central repository after confirmation. It does not remove copies already installed in projects.

### Projects

```text
anvil init [--name PROJECT]
anvil include NAME [--version VERSION]
anvil remove NAME
anvil sources
anvil build [SOURCE.cpp ...] [-o OUTPUT]
anvil list
anvil manual NAME
```

`init` creates `anvil-project.json`. Existing projects with `cpp-project.json` are automatically migrated on their next Anvil project operation. If both files exist, Anvil stops and asks you to resolve the conflict rather than guessing.

`include` copies the selected release to `my-lib/<name>`, verifies its hashes, and prints copy-ready `#include` directives. It never overwrites an existing installation. `remove` checks for local modifications and asks before deleting modified files.

`sources` lists all installed libraries' C++ source files and public include directories relative to the project root, then prints a copyable `g++` example.

`build` is a convenience wrapper for small projects. It compiles root `main.cpp` by default (or the project source files you pass), plus all `.cpp`, `.cc`, `.cxx`, and `.c++` files under installed libraries' declared source directories. It automatically passes their declared include directories to `g++`, uses C++17, and writes `build/<project-name>.exe` on Windows. Set another compiler with `anvil config compiler COMMAND`. For complex projects, use your preferred build system; Anvil does not configure it.

### Configuration and debugging

```text
anvil config show
anvil config root PATH
anvil config editor COMMAND
anvil config compiler COMMAND
anvil doctor
```

Configuration commands accept an executable name or path, not a shell command with extra arguments. Compiler paths containing spaces can be quoted in PowerShell.

## Metadata and integrity

`library.json` describes a library's public include and source directories, C++ standard, status, and other metadata. Project manifests use relative paths. Releases are copied snapshots and remain independent of the central repository after installation.

The build, source listing, and project commands do not integrate with or generate a specific build system. Anvil manages source distribution and provides a small optional `g++` wrapper; projects remain responsible for any advanced compiler, linker, platform, or build configuration.
