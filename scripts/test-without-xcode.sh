#!/bin/bash
# Runs the safety tests in Tests/ on a Mac that has only Apple's free Command Line Tools.
# With the full Xcode, use `swift test` instead.
set -euo pipefail
cd "$(dirname "$0")/.."
OUT="$PWD/.build/mini-tests"; rm -rf "$OUT"; mkdir -p "$OUT"
TESTS=Tests/TidyCoreTests/TidyCoreTests.swift
{
  echo 'import Foundation'; echo 'import XCTest'
  echo 'setvbuf(stdout, nil, _IOLBF, 0)'
  echo 'let tests: [(String, (TidyCoreTests) -> () throws -> Void)] = ['
  sed -nE 's/^    func (test[A-Za-z0-9_]+)\(\).*/    ("\1", TidyCoreTests.\1),/p' "$TESTS"
  echo ']'
  echo 'exit(XCTestCase.runAll(tests))'
} > "$OUT/main.swift"
LIB=(-swift-version 5 -suppress-warnings -emit-library -emit-module -parse-as-library)
swiftc "${LIB[@]}" -module-name XCTest scripts/mini-xctest/XCTest.swift -emit-module-path "$OUT/XCTest.swiftmodule" -o "$OUT/libXCTest.dylib"
swiftc "${LIB[@]}" -enable-testing -module-name TidyCore Sources/TidyCore/*.swift -emit-module-path "$OUT/TidyCore.swiftmodule" -o "$OUT/libTidyCore.dylib"
swiftc -swift-version 5 -suppress-warnings -I "$OUT" "$OUT/libXCTest.dylib" "$OUT/libTidyCore.dylib" -Xlinker -rpath -Xlinker "$OUT" "$TESTS" "$OUT/main.swift" -o "$OUT/run"
"$OUT/run"
