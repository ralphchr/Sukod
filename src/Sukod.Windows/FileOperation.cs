using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Sukod.Windows;

// The shell's own file operations, the documented way into the Recycle Bin. Unused members only keep the order.

[GeneratedComInterface, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
internal partial interface IFileOperation
{
    uint Advise(IFileOperationProgressSink sink);
    void Unadvise(uint cookie);
    void SetOperationFlags(uint flags);
    void SetProgressMessage(nint message);
    void SetProgressDialog(nint dialog);
    void SetProperties(nint properties);
    void SetOwnerWindow(nint window);
    void ApplyPropertiesToItem(nint item);
    void ApplyPropertiesToItems(nint items);
    void RenameItem(nint item, nint name, nint sink);
    void RenameItems(nint items, nint name);
    void MoveItem(nint item, nint folder, nint name, nint sink);
    void MoveItems(nint items, nint folder);
    void CopyItem(nint item, nint folder, nint name, nint sink);
    void CopyItems(nint items, nint folder);
    void DeleteItem(IShellItem item, nint sink);
    void DeleteItems(nint items);
    void NewItem(nint folder, uint attributes, nint name, nint template, nint sink);
    [PreserveSig] int PerformOperations();
    [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
}

[GeneratedComInterface, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
internal partial interface IFileOperationProgressSink
{
    void StartOperations();
    void FinishOperations(int result);
    void PreRenameItem(uint flags, nint item, nint name);
    void PostRenameItem(uint flags, nint item, nint name, int result, nint created);
    void PreMoveItem(uint flags, nint item, nint folder, nint name);
    void PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created);
    void PreCopyItem(uint flags, nint item, nint folder, nint name);
    void PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created);
    [PreserveSig] int PreDeleteItem(uint flags, nint item);
    void PostDeleteItem(uint flags, nint item, int result, nint created);
    void PreNewItem(uint flags, nint folder, nint name);
    void PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created);
    void UpdateProgress(uint total, uint done);
    void ResetTimer();
    void PauseTimer();
    void ResumeTimer();
}

[GeneratedComInterface, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
internal partial interface IShellItem
{
    void BindToHandler(nint context, in Guid handler, in Guid type, out nint result);
    void GetParent(out nint parent);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetDisplayName(uint kind);
}

/// <summary>Stops the deletion as soon as Windows would not use the Recycle Bin.</summary>
[GeneratedComClass]
internal sealed partial class RecycleOnly : IFileOperationProgressSink
{
    private const uint TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x80;
    private const int E_ABORT = unchecked((int)0x80004004);

    /// <summary>What Windows reported for the item, and whether it now has a place in the bin.</summary>
    public int Result { get; private set; }

    public bool Recycled { get; private set; }

    public int PreDeleteItem(uint flags, nint item) => (flags & TSF_DELETE_RECYCLE_IF_POSSIBLE) != 0 ? 0 : E_ABORT;

    public void PostDeleteItem(uint flags, nint item, int result, nint created)
    {
        Result = result;
        Recycled = result >= 0 && created != 0;
    }

    public void StartOperations() { }
    public void FinishOperations(int result) { }
    public void PreRenameItem(uint flags, nint item, nint name) { }
    public void PostRenameItem(uint flags, nint item, nint name, int result, nint created) { }
    public void PreMoveItem(uint flags, nint item, nint folder, nint name) { }
    public void PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created) { }
    public void PreCopyItem(uint flags, nint item, nint folder, nint name) { }
    public void PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created) { }
    public void PreNewItem(uint flags, nint folder, nint name) { }
    public void PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created) { }
    public void UpdateProgress(uint total, uint done) { }
    public void ResetTimer() { }
    public void PauseTimer() { }
    public void ResumeTimer() { }
}
