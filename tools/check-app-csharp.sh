#!/usr/bin/env bash
# Type-checks all C# of the WinUI app on Linux/macOS (where the XAML compiler can't run) by
# replacing XAML-generated partial classes with stubs. CI's Windows job is the real build.
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
python3 "$here/tools/xaml_stubs.py" "$here/src/Veyra.App" "$work/Generated"
cat > "$work/AppCheck.csproj" <<PROJ
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows10.0.22621.0</TargetFramework>
    <TargetPlatformMinVersion>10.0.19041.0</TargetPlatformMinVersion>
    <EnableWindowsTargeting>true</EnableWindowsTargeting>
    <OutputType>Library</OutputType>
    <RootNamespace>Veyra.App</RootNamespace>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <WindowsPackageType>None</WindowsPackageType>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <EnableDefaultPageItems>false</EnableDefaultPageItems>
    <EnableDefaultApplicationDefinition>false</EnableDefaultApplicationDefinition>
    <NoWarn>\$(NoWarn);CA1001;CA2213;CA1416</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$here/src/Veyra.App/**/*.cs" Exclude="$here/src/Veyra.App/obj/**;$here/src/Veyra.App/bin/**" />
    <Compile Include="Generated/*.cs" />
    <PackageReference Include="Microsoft.WindowsAppSDK" />
    <PackageReference Include="Microsoft.Windows.SDK.BuildTools" />
    <PackageReference Include="WinUIEx" />
    <PackageReference Include="Velopack" />
    <PackageReference Include="System.Security.Cryptography.ProtectedData" />
    <ProjectReference Include="$here/src/Veyra.Presentation/Veyra.Presentation.csproj" />
  </ItemGroup>
</Project>
PROJ
cp "$here/Directory.Build.props" "$here/Directory.Packages.props" "$work/"
dotnet msbuild "$work/AppCheck.csproj" -restore -t:Compile -nologo -v:q -p:UseWinUI=false "$@"
echo "C# type-check passed."
