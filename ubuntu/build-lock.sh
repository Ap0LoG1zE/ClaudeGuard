#!/bin/bash
set -eu
cd "$(dirname "$0")"
"${CLANG:-clang}" -O2 -g -target bpf -D__TARGET_ARCH_x86 -I/usr/include/x86_64-linux-gnu -fdebug-compilation-dir=. -fdebug-prefix-map="$HOME"=HOME -fdebug-prefix-map="$PWD"=. -c direct-lock.bpf.c -o "${1:-direct-lock.bpf.o}"
