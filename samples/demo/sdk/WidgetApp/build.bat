@echo off
:: Publish/run-mode sample for `wintool vs scan`: a self-extracting single exe.
dotnet publish "%~dp0WidgetApp.csproj" -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -o "%~dp0out"
