class Psuctl < Formula
  desc "Control programmable bench power supplies over USB serial"
  homepage "https://github.com/thoemmi/PsuCtl"
  license "MIT"
  head "https://github.com/thoemmi/PsuCtl.git", branch: "main"

  # Homebrew no longer ships the .NET SDK for Intel Macs.
  if OS.linux? || Hardware::CPU.arm?
    depends_on "dotnet" => :build
    depends_on "brotli"
    depends_on "openssl@4"
    depends_on "zstd"
  end

  on_linux do
    depends_on "icu4c"
  end

  def install
    ENV["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    ENV["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false"
    if OS.mac? && Hardware::CPU.intel?
      ENV.prepend_path "PATH", "/usr/local/share/dotnet"
    else
      ENV.prepend_path "LIBRARY_PATH", HOMEBREW_PREFIX/"lib"
    end

    # GitVersion needs a branch. For a detached release tag, use the pinned version.
    args = build.head? ? [] : ["-p:DisableGitVersionTask=true", "-p:Version=#{version}"]
    system "dotnet", "publish", "src/ThomasFreudenberg.PsuCtl.Cli", "--disable-build-servers",
           "-c", "Release", "-o", "publish", *args
    prefix.install "publish/THIRD-PARTY-NOTICES.txt", "publish/notices", "publish/assets"
    libexec.install "publish/psuctl", "publish/#{shared_library("libSystem.IO.Ports.Native")}"
    bin.install_symlink libexec/"psuctl"
  end

  test do
    %w[THIRD-PARTY-NOTICES.txt assets/psuctl.svg notices/dotnet-runtime.txt notices/system.io.ports.txt].each do |file|
      assert_predicate prefix/file, :size?
    end

    reported = shell_output("#{bin}/psuctl --version").strip
    assert_match(/^\d+\.\d+(-preview\.\d+)?$/, reported)
    assert_equal version.to_s, reported unless version.head?

    # Opening a missing port loads the native serial library without using hardware.
    shell_output("#{bin}/psuctl measure #{testpath}/missing-port 2>&1", 1)
  end
end
