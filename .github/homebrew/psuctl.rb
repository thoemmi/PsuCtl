class Psuctl < Formula
  desc "Control programmable bench power supplies over USB serial"
  homepage "https://github.com/thoemmi/PsuCtl"
  version "@VERSION@"
  license "MIT"

  on_macos do
    preserve_rpath

    on_arm do
      url "@URL@/psuctl-v@VERSION@-osx-arm64.tar.gz"
      sha256 "@osx-arm64@"
    end
    on_intel do
      url "@URL@/psuctl-v@VERSION@-osx-x64.tar.gz"
      sha256 "@osx-x64@"
    end
  end

  on_linux do
    depends_on "icu4c"

    on_arm do
      url "@URL@/psuctl-v@VERSION@-linux-arm64.tar.gz"
      sha256 "@linux-arm64@"
    end
    on_intel do
      url "@URL@/psuctl-v@VERSION@-linux-x64.tar.gz"
      sha256 "@linux-x64@"
    end
  end

  head do
    url "https://github.com/thoemmi/PsuCtl.git", branch: "main"

    # Homebrew no longer ships the .NET SDK for Intel Macs.
    if OS.linux? || Hardware::CPU.arm?
      depends_on "dotnet" => :build
      depends_on "brotli"
      depends_on "openssl@4"
      depends_on "zstd"
    end
  end

  def install
    if build.head?
      ENV["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
      ENV["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false"
      if OS.mac? && Hardware::CPU.intel?
        ENV.prepend_path "PATH", "/usr/local/share/dotnet"
      else
        ENV.prepend_path "LIBRARY_PATH", HOMEBREW_PREFIX/"lib"
      end
      system "dotnet", "publish", "src/ThomasFreudenberg.PsuCtl.Cli", "--disable-build-servers",
             "-c", "Release", "-o", "publish"
    end

    dir = build.head? ? buildpath/"publish" : buildpath
    prefix.install dir/"THIRD-PARTY-NOTICES.txt", dir/"notices", dir/"assets"
    libexec.install dir/"psuctl", dir/shared_library("libSystem.IO.Ports.Native")

    if OS.linux?
      # Native AOT loads ICU dynamically when opening a serial port.
      (bin/name).write_env_script libexec/"psuctl",
        LD_LIBRARY_PATH: "#{HOMEBREW_PREFIX}/opt/icu4c/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
    else
      bin.install_symlink libexec/"psuctl" => name
    end
  end

  test do
    %w[
      THIRD-PARTY-NOTICES.txt assets/psuctl.svg
      notices/dotnet-runtime.txt notices/system.io.ports.txt notices/modelcontextprotocol.txt
    ].each do |file|
      assert_predicate prefix/file, :size?
    end

    reported = shell_output("#{bin}/#{name} --version").strip
    assert_equal version.to_s, reported unless version.head?
    shell_output("#{bin}/#{name} ports")

    # Opening a missing port loads the native serial library without using hardware.
    shell_output("#{bin}/#{name} measure --port #{testpath}/missing-port 2>&1", 1)
  end
end
