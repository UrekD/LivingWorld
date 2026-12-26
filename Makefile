# The game install (Windows build, 1.7): defaults to the nearest folder at or above this one that holds
# Assembly-CSharp.dll or has a RimWorld/ subfolder that does (tools/rimworld-dir.sh).
ifndef RIMWORLD_DIR
RIMWORLD_DIR := $(shell tools/rimworld-dir.sh)
endif
ifeq ($(strip $(RIMWORLD_DIR)),)
ifneq ($(filter-out clean,$(or $(MAKECMDGOALS),build)),)
$(error No RimWorld install found at or above $(CURDIR) (or in a RimWorld/ subfolder of one); set RIMWORLD_DIR=/path/to/RimWorld)
endif
endif
export RIMWORLD_DIR

MOD_DIR  := Mods/LivingWorld
MOD_PROJ := $(MOD_DIR)/Source/LivingWorld/LivingWorld.csproj
DIST_DIR ?= $(CURDIR)/dist
STEAMCMD ?=
MOD_NAME  := LivingWorld
MOD_TITLE := Living World
export DIST_DIR STEAMCMD STEAM_USER CHANGENOTE MOD_NAME MOD_TITLE

.PHONY: build lint lint-fast test link dist publish publish-dry release clean

build:
	dotnet build $(MOD_PROJ) -c Release

# Mistakes that happened once, found in the text of the mod: no build needed. Every finding says how to repair it.
lint-fast:
	@if command -v python3 > /dev/null; then python3 tools/lint-mod.py --selftest && python3 tools/lint-mod.py; \
	else echo "lint-fast skipped: no python3 here. Run python3 tools/lint-mod.py where there is one, before you build."; fi

# Offline def check: every XML field and def reference against the game's real types (no game run needed).
lint: lint-fast build
	dotnet build tools/deflint -c Release -v quiet -nologo
	dotnet .work/deflint/deflint.dll $(RIMWORLD_DIR) $(MOD_DIR)

# In-game autotest under the headless harness (DAYS in-game days, PLAN normal|history|...).
DAYS ?= 10
PLAN ?= normal
test: lint
	tools/autotest.sh $(DAYS) $(PLAN)

# Make the game load this checkout (symlink in $(RIMWORLD_DIR)/Mods; no-op when overlaid on the install).
link:
	tools/link-mod.sh

# The DLL and the package are file targets: `make dist`/`make publish` rebuild only when a source or content
# file changed (`make build` still always asks dotnet, which is incremental).
MOD_DLL     := $(MOD_DIR)/Assemblies/LivingWorld.dll
MOD_SOURCES := $(shell find $(MOD_DIR)/Source -type f \( -name '*.cs' -o -name '*.csproj' \) -not -path '*/obj/*' -not -path '*/bin/*')
MOD_CONTENT := $(shell find $(MOD_DIR)/About $(MOD_DIR)/Defs $(MOD_DIR)/News $(MOD_DIR)/Patches $(MOD_DIR)/Languages $(MOD_DIR)/Textures -type f) $(MOD_DIR)/Analyzer.xml
DIST_ZIP    := $(DIST_DIR)/LivingWorld.zip

$(MOD_DLL): $(MOD_SOURCES)
	dotnet build $(MOD_PROJ) -c Release
	@touch $@

$(DIST_ZIP): $(MOD_DLL) $(MOD_CONTENT) LICENSE
	rm -rf -- "$(DIST_DIR)/LivingWorld" && mkdir -p -- "$(DIST_DIR)/LivingWorld"
	cp -r $(MOD_DIR)/About $(MOD_DIR)/Assemblies $(MOD_DIR)/Defs $(MOD_DIR)/News $(MOD_DIR)/Patches $(MOD_DIR)/Languages $(MOD_DIR)/Textures $(MOD_DIR)/Analyzer.xml LICENSE "$(DIST_DIR)/LivingWorld/"
	cd "$(DIST_DIR)" && rm -f LivingWorld.zip && python3 -m zipfile -c LivingWorld.zip LivingWorld
	@echo "Copy $(DIST_DIR)/LivingWorld/ (or unzip LivingWorld.zip) into RimWorld/Mods/ on the gaming PC"

dist: $(DIST_ZIP)

publish publish-dry: dist
	@tools/publish-workshop.sh "$@" "$$DIST_DIR" "$(MOD_DIR)"

# Cut a release: make release VERSION=0.2.0 [RELEASE_ARGS='--dry-run --no-workshop --retag'] (see tools/release.sh).
release:
	@test -n "$(VERSION)" || { echo "usage: make release VERSION=x.y.z [RELEASE_ARGS=--dry-run]"; exit 2; }
	tools/release.sh "$(VERSION)" $(RELEASE_ARGS)

clean:
	rm -rf $(MOD_DIR)/Assemblies $(MOD_DIR)/Source/*/bin $(MOD_DIR)/Source/*/obj
