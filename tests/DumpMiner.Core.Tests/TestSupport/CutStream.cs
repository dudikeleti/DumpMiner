// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Tests.TestSupport;

/// <summary>A response body whose connection is cut after <paramref name="sent"/>.</summary>
internal sealed class CutStream(byte[] sent) : MemoryStream(sent)
{
    // MemoryStream reads into a span through this one when a type derives from it.
    public override int Read(byte[] buffer, int offset, int count) =>
        Position < Length ? base.Read(buffer, offset, count) : throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.");
}
