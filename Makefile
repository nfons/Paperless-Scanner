# Paperless Scanner - convenience targets around the dotnet CLI.
# Requires the .NET 10 SDK (https://dotnet.microsoft.com/download).

APP     := src/PaperlessScanner
VERSION ?= 0.0.1
SINGLE  := -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true

MAC_APP        := publish/Paperless Scanner.app
MAC_ICONSET    := publish/AppIcon.iconset
BUNDLE_VERSION := $(firstword $(subst -, ,$(VERSION)))

define INFO_PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Paperless Scanner</string>
  <key>CFBundleDisplayName</key><string>Paperless Scanner</string>
  <key>CFBundleIdentifier</key><string>io.github.nfons.paperless-scanner</string>
  <key>CFBundleExecutable</key><string>paperless-scanner</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$(BUNDLE_VERSION)</string>
  <key>CFBundleVersion</key><string>$(BUNDLE_VERSION)</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.productivity</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSLocalNetworkUsageDescription</key><string>Paperless Scanner looks for scanners on your network and connects to your Paperless-ngx server.</string>
  <key>NSBonjourServices</key><array><string>_uscan._tcp</string><string>_uscans._tcp</string></array>
</dict>
</plist>
endef
export INFO_PLIST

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

# "Paperless Scanner.app" plus a zip in publish/. Run on a Mac.
# IDK if the intel version works...only tested on arm 
publish-macos: RID := osx-arm64
publish-macos-intel: RID := osx-x64
publish-macos publish-macos-intel:
	rm -rf "$(MAC_APP)" publish/$(RID) "$(MAC_ICONSET)"
	dotnet publish $(APP) -c Release -r $(RID) --self-contained -p:Version=$(VERSION) -o publish/$(RID)
	mkdir -p "$(MAC_APP)/Contents/MacOS" "$(MAC_APP)/Contents/Resources" "$(MAC_ICONSET)"
	cp -R publish/$(RID)/. "$(MAC_APP)/Contents/MacOS/"
	chmod +x "$(MAC_APP)/Contents/MacOS/paperless-scanner"
	printf '%s\n' "$$INFO_PLIST" > "$(MAC_APP)/Contents/Info.plist"
	@# Icon: not fatal, the app just shows the generic icon if this fails.
	-sips -s format png $(APP)/Assets/icon.ico --out publish/icon.png >/dev/null && \
	for s in 16 32 128 256 512; do \
	  sips -z $$s $$s publish/icon.png --out "$(MAC_ICONSET)/icon_$${s}x$${s}.png" >/dev/null; \
	  sips -z $$((s * 2)) $$((s * 2)) publish/icon.png --out "$(MAC_ICONSET)/icon_$${s}x$${s}@2x.png" >/dev/null; \
	done && iconutil -c icns "$(MAC_ICONSET)" -o "$(MAC_APP)/Contents/Resources/AppIcon.icns"
	@# Ad-hoc signature so Apple silicon will run it (not notarized). Sign every file under
	@# Contents/MacOS first (dylibs and the .NET assemblies codesign treats as nested code), then the
	@# bundle itself. --deep is deprecated and fails on any directory it mistakes for a bundle.
	find "$(MAC_APP)/Contents/MacOS" -type f ! -name paperless-scanner -exec codesign --force --sign - {} +
	codesign --force --sign - "$(MAC_APP)"
	codesign --verify --deep --strict "$(MAC_APP)"
	rm -rf "$(MAC_ICONSET)" publish/icon.png
	ditto -c -k --keepParent "$(MAC_APP)" publish/paperless-scanner-macos-$(RID:osx-%=%).zip

clean:
	dotnet clean -c Release
	rm -rf publish

.PHONY: all build test run demo publish-windows publish-macos publish-macos-intel clean
