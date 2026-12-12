# Paperless Scanner - convenience targets around the dotnet CLI.
# Requires the .NET 10 SDK (https://dotnet.microsoft.com/download).

APP     := src/PaperlessScanner
VERSION ?= 0.0.1
SINGLE  := -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true

all: build

build:
	dotnet build -c Release

test:
	dotnet test -c Release

run:
	dotnet run --project $(APP)

# Try the app without a scanner: a pretend device produces sample pages.
demo:
	dotnet run --project $(APP) -- --demo

# Single self-contained paperless-scanner.exe in publish/win-x64
publish-windows:
	dotnet publish $(APP) -c Release -r win-x64 --self-contained $(SINGLE) -p:Version=$(VERSION) -o publish/win-x64

# "Paperless Scanner.app" for Apple silicon / Intel in publish/ (run on a Mac)
publish-macos:
	./build/package-macos.sh osx-arm64 $(VERSION)

publish-macos-intel:
	./build/package-macos.sh osx-x64 $(VERSION)

clean:
	dotnet clean -c Release
	rm -rf publish

.PHONY: all build test run demo publish-windows publish-macos publish-macos-intel clean
