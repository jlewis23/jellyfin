using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MediaBrowser.MediaEncoding.BlurayMenu;

/// <summary>
/// A process in a Windows app container without any capabilities. It has no network access, and can only use the
/// files and folders it is given.
/// </summary>
internal sealed class AppContainerProcess : IDisposable
{
    private const int AlreadyExists = unchecked((int)0x800700B7);
    private const int StartWithStandardHandles = 0x100;
    private const uint CreateSuspended = 0x4;
    private const uint CreateUnicodeEnvironment = 0x400;
    private const uint CreateWithExtendedStartupInfo = 0x80000;
    private const uint CreateNoWindow = 0x08000000;
    private const nint AttributeHandleList = 0x20002;
    private const nint AttributeSecurityCapabilities = 0x20009;
    private const uint StillActive = 259;
    private const int JobExtendedLimitInformation = 9;
    private const uint JobKillOnClose = 0x2000;
    private const uint JobMemoryLimit = 0x200;

    private readonly SafeFileHandle _job;
    private readonly SafeFileHandle _process;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppContainerProcess"/> class.
    /// </summary>
    /// <param name="job">The job that the process is in.</param>
    /// <param name="process">The process.</param>
    /// <param name="input">What the process reads from.</param>
    /// <param name="output">What the process writes to.</param>
    /// <param name="errors">What the process writes errors to.</param>
    internal AppContainerProcess(SafeFileHandle job, SafeFileHandle process, Stream input, Stream output, Stream errors)
    {
        _job = job;
        _process = process;
        Input = input;
        Output = output;
        Errors = errors;
    }

    /// <summary>
    /// Gets what the process reads from the handle it was given for that.
    /// </summary>
    public Stream Input { get; }

    /// <summary>
    /// Gets what the process writes to the handle it was given for that.
    /// </summary>
    public Stream Output { get; }

    /// <summary>
    /// Gets the process's standard output and error output.
    /// </summary>
    public Stream Errors { get; }

    /// <summary>
    /// Gets the identity of an app container, creating the container if needed.
    /// </summary>
    /// <param name="name">The name of the container.</param>
    /// <returns>The identity.</returns>
    [SupportedOSPlatform("windows")]
    public static SecurityIdentifier GetContainer(string name)
    {
        var result = CreateAppContainerProfile(name, name, name, 0, 0, out var sid);
        if (result == AlreadyExists)
        {
            result = DeriveAppContainerSidFromAppContainerName(name, out sid);
        }

        Marshal.ThrowExceptionForHR(result);
        try
        {
            return new SecurityIdentifier(sid);
        }
        finally
        {
            FreeSid(sid);
        }
    }

    /// <summary>
    /// Lets an app container use a folder and what is in it.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="container">The container.</param>
    /// <param name="rights">What it may do.</param>
    /// <exception cref="InvalidOperationException">This process may not change who can use the folder.</exception>
    [SupportedOSPlatform("windows")]
    public static void GrantAccess(DirectoryInfo folder, SecurityIdentifier container, FileSystemRights rights)
    {
        var security = folder.GetAccessControl(AccessControlSections.Access);
        if (IsGranted(security, container, rights))
        {
            return;
        }

        security.AddAccessRule(new FileSystemAccessRule(
            container,
            rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        try
        {
            folder.SetAccessControl(security);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException(
                $"App containers can't use {folder.FullName}, and the server may not change that. Let ALL APPLICATION PACKAGES read the folder.",
                ex);
        }
    }

    /// <summary>
    /// Checks whether an app container can already use a folder.
    /// </summary>
    /// <param name="security">The folder's access rules.</param>
    /// <param name="container">The container.</param>
    /// <param name="rights">What it has to be able to do.</param>
    /// <returns><c>true</c> if it can.</returns>
    [SupportedOSPlatform("windows")]
    internal static bool IsGranted(DirectorySecurity security, SecurityIdentifier container, FileSystemRights rights)
    {
        // Windows gives every app container access to folders such as Program Files.
        var allContainers = new SecurityIdentifier("S-1-15-2-1");
        return security.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Any(r => r.AccessControlType == AccessControlType.Allow
                && (r.IdentityReference.Equals(container) || r.IdentityReference.Equals(allContainers))
                && !r.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
                && (r.FileSystemRights & rights) == rights);
    }

    /// <summary>
    /// Starts a process.
    /// </summary>
    /// <param name="container">The app container to run it in.</param>
    /// <param name="fileName">The program.</param>
    /// <param name="arguments">The arguments, given the process's handles of <paramref name="file"/>, <see cref="Input"/> and <see cref="Output"/>.</param>
    /// <param name="environment">The environment variables. The process gets no others.</param>
    /// <param name="workFolder">The working directory.</param>
    /// <param name="file">A file that the process may read.</param>
    /// <param name="maxMemory">How much memory the process can get, in bytes.</param>
    /// <returns>The process. It ends when this is disposed, or with this process.</returns>
    [SupportedOSPlatform("windows")]
    public static AppContainerProcess Start(
        SecurityIdentifier container,
        string fileName,
        Func<nint, nint, nint, IReadOnlyList<string>> arguments,
        IReadOnlyDictionary<string, string> environment,
        string workFolder,
        SafeFileHandle file,
        long maxMemory)
    {
        var job = CreateJob(maxMemory);
        SafeFileHandle processHandle;
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        using var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var errors = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        if (!DuplicateHandle(GetCurrentProcess(), file, GetCurrentProcess(), out var inheritedFile, 0, true, 2))
        {
            throw new Win32Exception();
        }

        var sid = new byte[container.BinaryLength];
        container.GetBinaryForm(sid, 0);
        nint[] handles =
        [
            inheritedFile.DangerousGetHandle(),
            input.ClientSafePipeHandle.DangerousGetHandle(),
            output.ClientSafePipeHandle.DangerousGetHandle(),
            errors.ClientSafePipeHandle.DangerousGetHandle()
        ];
        var pinnedSid = GCHandle.Alloc(sid, GCHandleType.Pinned);
        var pinnedHandles = GCHandle.Alloc(handles, GCHandleType.Pinned);
        var pinnedCapabilities = GCHandle.Alloc(new nint[] { pinnedSid.AddrOfPinnedObject(), 0, 0 }, GCHandleType.Pinned);
        nint size = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref size);
        var attributes = Marshal.AllocHGlobal(size);
        var environmentBlock = Marshal.StringToHGlobalUni(
            string.Concat(environment.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e => e.Key + "=" + e.Value + "\0")) + "\0");
        try
        {
            if (!InitializeProcThreadAttributeList(attributes, 2, 0, ref size)
                || !UpdateProcThreadAttribute(attributes, 0, AttributeSecurityCapabilities, pinnedCapabilities.AddrOfPinnedObject(), 3 * nint.Size, 0, 0)
                || !UpdateProcThreadAttribute(attributes, 0, AttributeHandleList, pinnedHandles.AddrOfPinnedObject(), handles.Length * nint.Size, 0, 0))
            {
                throw new Win32Exception();
            }

            var startupInfo = new StartupInfo
            {
                Size = Marshal.SizeOf<StartupInfo>(),
                Flags = StartWithStandardHandles,
                StandardOutput = handles[3],
                StandardError = handles[3],
                Attributes = attributes
            };
            var commandLine = new StringBuilder(Quote(fileName));
            foreach (var argument in arguments(handles[0], handles[1], handles[2]))
            {
                commandLine.Append(' ').Append(Quote(argument));
            }

            if (!CreateProcess(
                fileName,
                (commandLine + "\0").ToCharArray(),
                0,
                0,
                true,
                CreateSuspended | CreateUnicodeEnvironment | CreateWithExtendedStartupInfo | CreateNoWindow,
                environmentBlock,
                workFolder,
                ref startupInfo,
                out var process))
            {
                throw new Win32Exception();
            }

            // Not before it is in the job may the process run, so that it can't outlive the server.
            processHandle = new SafeFileHandle(process.Process, true);
            using var threadHandle = new SafeFileHandle(process.Thread, true);
            if (!AssignProcessToJobObject(job, processHandle))
            {
                var error = new Win32Exception();
                TerminateProcess(processHandle, 1);
                processHandle.Dispose();
                throw error;
            }

            _ = ResumeThread(threadHandle);
        }
        catch
        {
            job.Dispose();
            throw;
        }
        finally
        {
            DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(environmentBlock);
            pinnedSid.Free();
            pinnedHandles.Free();
            pinnedCapabilities.Free();
            inheritedFile.Dispose();
        }

        return new AppContainerProcess(job, processHandle, Detach(input, FileAccess.Write), Detach(output, FileAccess.Read), Detach(errors, FileAccess.Read));
    }

    /// <summary>
    /// Gets the exit code.
    /// </summary>
    /// <returns>The exit code, or <c>null</c> if the process is still running.</returns>
    public uint? GetExitCode()
        => GetExitCodeProcess(_process, out var code) && code != StillActive ? code : null;

    /// <summary>
    /// Ends the process.
    /// </summary>
    public void Dispose()
    {
        _process.Dispose();
        _job.Dispose();
        try
        {
            Input.Dispose();
        }
        catch (IOException)
        {
            // It didn't read everything it was sent.
        }

        Output.Dispose();
        Errors.Dispose();
    }

    private static string Quote(string argument) => "\"" + argument + "\"";

    // The pipe's other end has to be closed on this side, or reading would never end.
    private static FileStream Detach(AnonymousPipeServerStream pipe, FileAccess access)
    {
        pipe.DisposeLocalCopyOfClientHandle();
        if (!DuplicateHandle(GetCurrentProcess(), pipe.SafePipeHandle, GetCurrentProcess(), out var handle, 0, false, 2))
        {
            throw new Win32Exception();
        }

        return new FileStream(handle, access, 1, false);
    }

    private static SafeFileHandle CreateJob(long maxMemory)
    {
        var job = CreateJobObject(0, null);
        var limits = new JobLimits { Flags = JobKillOnClose | JobMemoryLimit, JobMemory = (nint)maxMemory };
        if (job.IsInvalid || !SetInformationJobObject(job, JobExtendedLimitInformation, ref limits, Marshal.SizeOf<JobLimits>()))
        {
            throw new Win32Exception();
        }

        return job;
    }

    [DllImport("userenv", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateAppContainerProfile(string name, string displayName, string description, nint capabilities, int capabilityCount, out nint sid);

    [DllImport("userenv", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DeriveAppContainerSidFromAppContainerName(string name, out nint sid);

    [DllImport("advapi32")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint FreeSid(nint sid);

    [DllImport("kernel32", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);

    [DllImport("kernel32", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, nint value, nint size, nint previousValue, nint returnSize);

    [DllImport("kernel32")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void DeleteProcThreadAttributeList(nint list);

    [DllImport("kernel32", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(
        string application,
        [In, Out] char[] commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint flags,
        nint environment,
        string currentDirectory,
        ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    [DllImport("kernel32")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ResumeThread(SafeFileHandle thread);

    [DllImport("kernel32")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeFileHandle process, uint exitCode);

    [DllImport("kernel32")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeFileHandle process, out uint exitCode);

    [DllImport("kernel32")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(
        nint sourceProcess,
        SafeHandle source,
        nint targetProcess,
        out SafeFileHandle target,
        uint access,
        [MarshalAs(UnmanagedType.Bool)] bool isInheritable,
        uint options);

    [DllImport("kernel32", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateJobObject(nint attributes, string? name);

    [DllImport("kernel32", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref JobLimits information, int length);

    [DllImport("kernel32", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int CharactersWide;
        public int CharactersHigh;
        public int Fill;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public nint Reserved2;
        public nint StandardInput;
        public nint StandardOutput;
        public nint StandardError;
        public nint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public long ProcessTime;
        public long JobTime;
        public uint Flags;
        public nint MinWorkingSet;
        public nint MaxWorkingSet;
        public uint ActiveProcesses;
        public nint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperations;
        public ulong WriteOperations;
        public ulong OtherOperations;
        public ulong ReadBytes;
        public ulong WriteBytes;
        public ulong OtherBytes;
        public nint ProcessMemory;
        public nint JobMemory;
        public nint PeakProcessMemory;
        public nint PeakJobMemory;
    }
}
