using System.Runtime.InteropServices;

namespace AfterClean.Windows.Recycling;

// Declarations follow shobjidl_core.h; the member order is the binary contract. Unused members
// keep their place and take no arguments that matter here.
#pragma warning disable IDE1006

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    void BindToHandler(nint context, in Guid handler, in Guid iid, out nint result);

    void GetParent(out IShellItem parent);

    void GetDisplayName(uint form, out nint name);

    void GetAttributes(uint mask, out uint attributes);

    void Compare(IShellItem other, uint hint, out int order);
}

[ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperation
{
    uint Advise(IFileOperationProgressSink sink);

    void Unadvise(uint cookie);

    void SetOperationFlags(uint flags);

    void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);

    void SetProgressDialog(nint dialog);

    void SetProperties(nint properties);

    void SetOwnerWindow(nint window);

    void ApplyPropertiesToItem(IShellItem item);

    void ApplyPropertiesToItems(nint items);

    void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);

    void RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string name);

    void MoveItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);

    void MoveItems(nint items, IShellItem folder);

    void CopyItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);

    void CopyItems(nint items, IShellItem folder);

    void DeleteItem(IShellItem item, nint sink);

    void DeleteItems(nint items);

    void NewItem(
        IShellItem folder,
        uint attributes,
        [MarshalAs(UnmanagedType.LPWStr)] string name,
        [MarshalAs(UnmanagedType.LPWStr)] string? template,
        nint sink);

    [PreserveSig]
    int PerformOperations();

    [return: MarshalAs(UnmanagedType.Bool)]
    bool GetAnyOperationsAborted();
}

[ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperationProgressSink
{
    [PreserveSig]
    int StartOperations();

    [PreserveSig]
    int FinishOperations(int result);

    [PreserveSig]
    int PreRenameItem(uint flags, nint item, nint name);

    [PreserveSig]
    int PostRenameItem(uint flags, nint item, nint name, int result, nint created);

    [PreserveSig]
    int PreMoveItem(uint flags, nint item, nint folder, nint name);

    [PreserveSig]
    int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created);

    [PreserveSig]
    int PreCopyItem(uint flags, nint item, nint folder, nint name);

    [PreserveSig]
    int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created);

    [PreserveSig]
    int PreDeleteItem(uint flags, nint item);

    [PreserveSig]
    int PostDeleteItem(uint flags, nint item, int result, nint created);

    [PreserveSig]
    int PreNewItem(uint flags, nint folder, nint name);

    [PreserveSig]
    int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint item);

    [PreserveSig]
    int UpdateProgress(uint total, uint done);

    [PreserveSig]
    int ResetTimer();

    [PreserveSig]
    int PauseTimer();

    [PreserveSig]
    int ResumeTimer();
}
