// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using Morphir.TestSupport.Drivers;

namespace Morphir.Tooling.Tests.Features.Extensions;

/// <summary>The install driver only writes the package here, so a command is an error of the test.</summary>
internal sealed class NoCli : ICliDriver
{
    public TestTarget Target { get; } = new TestTarget.DevelopmentBuild();

    public Morphir.TestSupport.Drivers.MorphirHost Host => Morphir.TestSupport.Drivers.MorphirHost.Native;

    public Task<CommandResult> RunAsync(IReadOnlyList<string> arguments, CliRunOptions? options = null, CancellationToken cancellation = default) =>
        throw new InvalidOperationException("The test runs no command.");

    public Task<CommandResult> RunCommandLineAsync(string commandLine, CliRunOptions? options = null, CancellationToken cancellation = default) =>
        throw new InvalidOperationException("The test runs no command.");
}
