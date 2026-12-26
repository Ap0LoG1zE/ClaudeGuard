#!/bin/bash
set -eu
rm -f "$HOME/.local/bin/claude-guard" "$HOME/.local/share/applications/claude-guard-"{desktop,check,clean}.desktop
rm -rf "${HOME:?}/.local/share/claude-guard"
echo "已卸载。配置、清理副本和报告已保留。"
