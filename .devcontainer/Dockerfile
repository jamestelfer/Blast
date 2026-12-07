# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/devcontainers/base:2-trixie

# mise installs the .NET SDK, the .NET 8 runtime and just from mise.toml, matching CI.
RUN <<EOF_RUN
  set -eux
  export DEBIAN_FRONTEND=noninteractive
  apt-get update
  apt-get install -y --no-install-recommends extrepo libicu76
  extrepo enable mise
  apt-get remove -y --auto-remove extrepo
  apt-get update
  apt-get install -y --no-install-recommends mise
  rm -rf /var/lib/apt/lists/*
  echo 'eval "$(mise activate bash)"' >> /etc/bash.bashrc
  echo 'eval "$(mise activate zsh)"' >> /etc/zsh/zshrc
EOF_RUN
