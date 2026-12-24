// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Uploads;

/// <summary>An event that nobody subscribed to is raised without a check.</summary>
public sealed class UploadFinishedProgram : CrashProgram
{
    private readonly List<Upload> _uploads = [];
    private int _finished;

    public override string Name => "upload-finished";

    public override string Title => "An upload that nothing listens to ends, and raises its event without asking whether anyone subscribed.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Uploads.Upload.Complete", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Uploads.Upload.Finished").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 20; i++)
        {
            var upload = new Upload { File = $"photo-{i}.jpg" };
            if (i != 11)
            {
                upload.Finished += Count;
            }

            _uploads.Add(upload);
        }
    }

    public override void Repair() => _uploads[11].Finished += Count;

    public override void RepairDecoys() => _uploads[11].Failed += Count;

    public override void Run()
    {
        foreach (Upload upload in _uploads)
        {
            upload.Complete(1_000);
        }
    }

    private void Count(Upload upload, int bytes) => _finished += bytes;
}

public sealed class Upload
{
    public event Action<Upload, int> Finished;

    public event Action<Upload, int> Failed;

    public string File;
    public bool Done;

    public bool CanFail => Failed is not null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Complete(int bytes)
    {
        Done = true;
        Finished(this, bytes);
    }
}
