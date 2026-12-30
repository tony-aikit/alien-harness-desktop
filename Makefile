ALIEN_DIR ?= /Users/tonynguyen/.gemini/antigravity/scratch/alienlang/alien
HARNESS_BIN ?= /Users/tonynguyen/.gemini/antigravity/scratch/alienlang/alien-harness/build/alien-harness
AGUL_DESKTOP_DIST ?= /Users/tonynguyen/.gemini/antigravity/scratch/Adaptive-Generative-UI-Library-AGUL/packages/desktop/dist/index.js
DSH_INVENTORY ?= /Users/tonynguyen/.gemini/antigravity/brain/1a51ee96-08db-46cb-8b26-e3f5e0eb83f7/scratch/dsh_392_inventory.json

ALIEN := $(ALIEN_DIR)/build/alien
ALIEN_RUN := $(ALIEN_DIR)/build/alien-run
ALIEN_FMT := $(ALIEN_DIR)/build/alien-fmt
ALIEN_PIT ?= $(shell command -v alien-pit 2>/dev/null || echo $(HOME)/.local/bin/alien-pit)
ALIEN_LIB := $(ALIEN_DIR)/lib
PIT_JOBS ?= 4
PIT_MIN_SCORE ?= 9000

PLUGINS := desktop_ir action_cards chunked_list command_palette goal_driver plugin_registry model_registry session_sync protocol_gateway
PLUGIN_SRCS := $(patsubst %,src/plugins/%.aln,$(PLUGINS))
TEST_SRCS := $(patsubst %,tests/pit_%_test.aln,$(PLUGINS))
HANDWRITTEN_ALN := $(PLUGIN_SRCS) $(TEST_SRCS) src/ade/ade_cli.aln src/ade/ade_touch_ui.aln

.PHONY: all agul-emit sync-models fmt-check check test pit touch-emit swift-build macos-app e2e bench verify clean

all: agul-emit sync-models check test touch-emit e2e swift-build macos-app

sync-models:
	node scripts/sync_models_dev.mjs

agul-emit:
	AGUL_DESKTOP_DIST="$(AGUL_DESKTOP_DIST)" DSH_INVENTORY="$(DSH_INVENTORY)" node agul/generate_ade_spec.mjs

fmt-check:
	$(ALIEN_FMT) --check $(HANDWRITTEN_ALN)

check:
	@for f in $(PLUGIN_SRCS); do \
		echo "[check] $$f"; \
		$(ALIEN) --check-only --strict-types --caps none --lib-dir src/plugins --lib-dir $(ALIEN_LIB) --file $$f || exit 1; \
	done
	@echo "[check] src/ade/ade_surface_ir.aln"
	$(ALIEN) --check-only --strict-types --caps none --lib-dir $(ALIEN_LIB) --file src/ade/ade_surface_ir.aln

test:
	@mkdir -p build/tests
	@for p in $(PLUGINS); do \
		echo "[test -O2] $$p"; \
		$(ALIEN) --acr --strict-types --lib-dir src/plugins --lib-dir $(ALIEN_LIB) -O2 --file tests/pit_$${p}_test.aln --bin build/tests/$${p}_o2 || exit 1; \
		build/tests/$${p}_o2 || exit 1; \
		echo "[test gc64k] $$p"; \
		$(ALIEN_RUN) --no-cache --strict-types --lib-dir src/plugins --lib-dir $(ALIEN_LIB) --gc-size 65536 tests/pit_$${p}_test.aln || exit 1; \
	done

pit:
	@set -eu; \
	if [ ! -x "$(ALIEN_PIT)" ]; then \
		echo "pit: missing alien-pit at $(ALIEN_PIT)" >&2; exit 1; \
	fi; \
	mkdir -p build/pit; \
	for p in $(PLUGINS); do \
		echo "[pit] $$p"; \
		"$(ALIEN_PIT)" run --target "src/plugins/$${p}.aln" --jobs "$(PIT_JOBS)" --stage-dir . \
			--min-score "$(PIT_MIN_SCORE)" \
			--build-cmd "mkdir -p build/pit && $(ALIEN) --no-cache --strict-types --lib-dir src/plugins --lib-dir $(ALIEN_LIB) --file tests/pit_$${p}_test.aln --link-exe build/pit/$${p}-test" \
			--test-cmd "./build/pit/$${p}-test" || exit 1; \
	done

touch-emit:
	@mkdir -p build/touch-swift-headless macos/AlienHarnessADE/Sources/AlienHarnessADECore
	$(ALIEN_RUN) --no-cache $(ALIEN_DIR)/examples/touch/emit_bytecode.aln src/ade/ade_touch_ui.aln build/ade_touch_ui.ambc
	$(ALIEN_RUN) --lib-dir $(ALIEN_LIB) $(ALIEN_DIR)/examples/touch/emit_swift.aln src/ade/ade_touch_ui.aln --out build/touch-swift-headless --app-name AlienHarnessADETouch --mode eject --headless --release --force
	cd build/touch-swift-headless && swift build
	$(ALIEN_RUN) --lib-dir $(ALIEN_LIB) $(ALIEN_DIR)/examples/touch/emit_swift.aln src/ade/ade_touch_ui.aln --out macos/AlienHarnessADE/Sources/AlienHarnessADECore/AlienHarnessADETouchGenerated.swift --app-name AlienHarnessADETouch --mode codegen --release --force

swift-build:
	cd macos/AlienHarnessADE && swift build -c release
	macos/AlienHarnessADE/.build/release/AlienHarnessADE --smoke-rpc --harness "$(HARNESS_BIN)" --workspace "$(CURDIR)"
	macos/AlienHarnessADE/.build/release/AlienHarnessADE --smoke-import
	macos/AlienHarnessADE/.build/release/AlienHarnessADE --smoke-protocols --harness "$(HARNESS_BIN)" --workspace "$(CURDIR)"
	macos/AlienHarnessADE/.build/release/AlienHarnessADE --verify-window --workspace "$(CURDIR)"

macos-app: swift-build
	@rm -rf build/AlienHarnessADE.app
	@mkdir -p build/AlienHarnessADE.app/Contents/MacOS build/AlienHarnessADE.app/Contents/Resources
	@cp macos/AlienHarnessADE/.build/release/AlienHarnessADE build/AlienHarnessADE.app/Contents/MacOS/AlienHarnessADE
	@printf '%s\n' \
		'<?xml version="1.0" encoding="UTF-8"?>' \
		'<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">' \
		'<plist version="1.0"><dict>' \
		'  <key>CFBundleName</key><string>Alien Harness ADE</string>' \
		'  <key>CFBundleDisplayName</key><string>Alien Harness ADE</string>' \
		'  <key>CFBundleExecutable</key><string>AlienHarnessADE</string>' \
		'  <key>CFBundleIdentifier</key><string>io.tuannx.alien-harness-desktop</string>' \
		'  <key>CFBundlePackageType</key><string>APPL</string>' \
		'  <key>CFBundleShortVersionString</key><string>0.2.0</string>' \
		'  <key>CFBundleVersion</key><string>1</string>' \
		'  <key>LSMinimumSystemVersion</key><string>14.0</string>' \
		'  <key>NSHighResolutionCapable</key><true/>' \
		'</dict></plist>' > build/AlienHarnessADE.app/Contents/Info.plist
	@echo "[PASS] macos-app: build/AlienHarnessADE.app"

build/alien-harness-desktop: src/ade/ade_cli.aln src/ade/ade_surface_ir.aln $(PLUGIN_SRCS)
	@mkdir -p build
	$(ALIEN) --acr --strict-types --lib-dir src/plugins --lib-dir src/ade --lib-dir $(ALIEN_LIB) -O2 --file src/ade/ade_cli.aln --bin build/alien-harness-desktop

e2e: build/alien-harness-desktop
	build/alien-harness-desktop --check-spec
	build/alien-harness-desktop --rpc-smoke --harness "$(HARNESS_BIN)" --workspace "$(CURDIR)"
	build/alien-harness-desktop --acp-smoke --harness "$(HARNESS_BIN)" --workspace "$(CURDIR)"

bench: build/alien-harness-desktop
	build/alien-harness-desktop --bench

verify:
	ALIEN_DIR="$(ALIEN_DIR)" HARNESS_BIN="$(HARNESS_BIN)" AGUL_DESKTOP_DIST="$(AGUL_DESKTOP_DIST)" python3 scripts/verify_parity.py

clean:
	rm -rf build macos/AlienHarnessADE/.build
