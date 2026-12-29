using ATR.Web.Platform.Access;

namespace ATR.Web.Tests;

/// <summary>
/// The memory limit read from cgroup v2 files, over a made-up <c>proc</c> and <c>sys</c>: the smallest limit from the
/// process's own cgroup up to the hierarchy's root, and what leaves it not known. A read that fails is never no limit,
/// and it hands out none of the limits it had read.
/// </summary>
[TestFixture]
public sealed class MemoryLimitTests
{
    private const long MiB = 1024 * 1024;
    private const string Service = "/system.slice/app.service";

    private string _root = null!;

    [SetUp]
    public void CreateRoot() => _root = Directory.CreateTempSubdirectory("atr-web-cgroup-").FullName;

    [TearDown]
    public void DeleteRoot() => Directory.Delete(_root, recursive: true);

    private void WriteMembership(string text)
    {
        Directory.CreateDirectory(Path.Join(_root, "proc/self"));
        File.WriteAllText(Path.Join(_root, "proc/self/cgroup"), text);
    }

    /// <summary>Makes the cgroup's directory, with a <c>memory.max</c> of <paramref name="memoryMax"/> unless it is
    /// null.</summary>
    private void AddCgroup(string path, string? memoryMax)
    {
        var directory = Directory.CreateDirectory(Path.Join(_root, "sys/fs/cgroup", path)).FullName;
        if (memoryMax is not null)
        {
            File.WriteAllText(Path.Join(directory, "memory.max"), memoryMax);
        }
    }

    /// <summary>The process in <see cref="Service"/>, under a slice, under the root, which has no file.</summary>
    private MemoryLimit ReadService(string? slice, string? service)
    {
        WriteMembership($"0::{Service}\n");
        AddCgroup("/system.slice", slice);
        AddCgroup(Service, service);
        return MemoryLimit.Read(_root);
    }

    [TestCase("max\n", "536870912\n", 512, TestName = "TheOwnLimitUnderASliceWithoutOne")]
    [TestCase("268435456\n", "536870912\n", 256, TestName = "ATighterAncestor")]
    [TestCase("1073741824\n", "536870912\n", 512, TestName = "AWiderAncestor")]
    [TestCase("268435456\n", "max\n", 256, TestName = "AnAncestorsLimitAlone")]
    [TestCase("268435456\n", null, 256, TestName = "AnAncestorsLimitWhereTheOwnCgroupHasNoFile")]
    [TestCase(null, "536870912", 512, TestName = "WithoutALineFeed")]
    [TestCase("max\n", "0\n", 0, TestName = "ALimitOfZeroIsALimit")]
    public void TheSmallestLimitUpToTheRootIsTheLimit(string? slice, string? service, long limitMiB) =>
        Assert.That(ReadService(slice, service), Is.EqualTo(MemoryLimit.Of(limitMiB * MiB)));

    [TestCase("max\n", "max\n")]
    [TestCase(null, null)]
    [TestCase(null, "max")]
    public void WithoutAFiniteLimitThereIsNone(string? slice, string? service) =>
        Assert.That(ReadService(slice, service), Is.EqualTo(MemoryLimit.None));

    /// <summary>In the hierarchy's root, and in a container, whose own cgroup reads as the root and has the
    /// file.</summary>
    [TestCase(null, null)]
    [TestCase("536870912\n", 536870912L)]
    public void AProcessInTheRootReadsTheRootAlone(string? memoryMax, long? limit)
    {
        WriteMembership("0::/\n");
        AddCgroup("/", memoryMax);
        Assert.That(MemoryLimit.Read(_root), Is.EqualTo(limit is { } bytes ? MemoryLimit.Of(bytes) : MemoryLimit.None));
    }

    /// <summary>A hybrid host's lines of cgroup v1 stand beside the one that is read.</summary>
    [Test]
    public void TheLineOfCgroupV2IsFoundAmongOthers()
    {
        AddCgroup(Service, "536870912\n");
        WriteMembership($"12:memory:/other\n1:name=systemd:/other\n0::{Service}\n");
        Assert.That(MemoryLimit.Read(_root), Is.EqualTo(MemoryLimit.Of(512 * MiB)));
    }

    [TestCase("")]
    [TestCase("\n")]
    [TestCase("-1\n")]
    [TestCase("+1\n")]
    [TestCase(" 536870912\n")]
    [TestCase("536870912\n\n")]
    [TestCase("536870912 \n")]
    [TestCase("536,870,912\n")]
    [TestCase("0x20000000\n")]
    [TestCase("512M\n")]
    [TestCase("Max\n")]
    [TestCase("maximum\n")]
    [TestCase("9223372036854775808\n", Description = "one past a signed 64-bit number")]
    [TestCase("00000000000000000000000000536870912\n", Description = "past the size bound")]
    public void AFileOutOfItsFormLeavesTheLimitNotKnown(string memoryMax)
    {
        // The limit read in the cgroup below is no answer while an ancestor's is not known.
        var limit = ReadService(slice: memoryMax, service: "536870912\n");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(limit.Bytes, Is.Null);
            Assert.That(limit.ReadFailure, Does.Contain(Path.Join(_root, "sys/fs/cgroup/system.slice/memory.max")));
        }
    }

    [Test]
    public void AFileThatCannotBeReadLeavesTheLimitNotKnown()
    {
        // Opening a directory for reading fails as an access that is denied does, for every account.
        AddCgroup("/system.slice/memory.max", null);
        var limit = ReadService(slice: null, service: "536870912\n");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(limit.Bytes, Is.Null);
            Assert.That(limit.ReadFailure, Does.Contain("system.slice/memory.max"));
        }
    }

    /// <summary>A cgroup that is not where the hierarchy is read, as under a hybrid host's other mount, is not
    /// a cgroup without a limit.</summary>
    [Test]
    public void AMissingCgroupLeavesTheLimitNotKnown()
    {
        WriteMembership($"0::{Service}\n");
        AddCgroup("/system.slice", "536870912\n");
        var limit = MemoryLimit.Read(_root);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(limit.Bytes, Is.Null);
            Assert.That(limit.ReadFailure, Does.Contain(Service));
        }
    }

    [TestCase("", Description = "no line")]
    [TestCase("12:memory:/system.slice\n", Description = "cgroup v1 alone")]
    [TestCase("0::\n")]
    [TestCase("0::system.slice\n")]
    [TestCase("0::/../other.slice\n", Description = "outside the process's cgroup namespace")]
    [TestCase("0::/system.slice/../other.slice\n")]
    [TestCase("0::/system.slice/.\n")]
    [TestCase("0::/system.slice//app.service\n")]
    [TestCase("0::/system.slice/\n")]
    public void AMembershipOutOfItsFormLeavesTheLimitNotKnown(string membership)
    {
        AddCgroup("/system.slice", "536870912\n");
        AddCgroup("/other.slice", "536870912\n");
        WriteMembership(membership);
        var limit = MemoryLimit.Read(_root);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(limit.Bytes, Is.Null);
            Assert.That(limit.ReadFailure, Does.Contain("/proc/self/cgroup"));
        }
    }

    [Test]
    public void AMembershipPastItsSizeBoundLeavesTheLimitNotKnown()
    {
        AddCgroup(Service, "536870912\n");
        WriteMembership($"0::{Service}\n" + new string('\n', 16 * 1024));
        Assert.That(MemoryLimit.Read(_root).ReadFailure, Does.Contain("longer than 16384 bytes"));
    }

    [Test]
    public void AHostWithoutTheFilesLeavesTheLimitNotKnown() =>
        Assert.That(MemoryLimit.Read(_root).ReadFailure, Does.Contain("proc/self/cgroup"));

    /// <summary>The kernel's own files, which state a length of 0: this process's limit is read, whatever it
    /// is.</summary>
    [Test]
    public void TheKernelsFilesAreRead()
    {
        Assume.That(File.ReadAllText("/proc/self/cgroup"), Does.Contain("0::/"), "a host with cgroup v2");
        Assert.That(MemoryLimit.Read().ReadFailure, Is.Null);
    }
}
