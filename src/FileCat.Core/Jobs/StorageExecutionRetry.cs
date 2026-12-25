using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Jobs;

/// <summary>Only pre-call ownership/preparation may retry. No admitted mutation or uncertain result enters here.</summary>
internal static class StorageExecutionRetry
{
    [Technical]
    internal const string SharingSkipped = "sharing-skipped", KeySkipped = "efs-key-skipped";

    internal static T Run<T>(Job job, string path, Func<T> prepare)
    {
        int attempts = 0;
        while (true)
        {
            job.Checkpoint();
            try { return prepare(); }
            catch (StorageKeyWaitException wait)
            {
                var decision = job.Ask(new ConfirmRequest(JobsMsg.EfsKeyNotAvailable, wait.Problem.Text.ToString(), path, "storage-key-wait",
                    [DecisionAction.Retry, DecisionAction.Proceed, DecisionAction.Skip, DecisionAction.CancelJob])
                { InitialAction = DecisionAction.Retry, ProceedLabel = JobsMsg.DecryptAnyway });
                job.Checkpoint();
                if (decision.Action == DecisionAction.Retry) { attempts = 0; continue; }
                if (decision.Action == DecisionAction.Proceed) { wait.Proceed(); continue; }
                throw new StorageInspectionException(new(StorageReasonKind.PermissionOrPolicy, KeySkipped,
                    JobsMsg.ThisItemSkippedBecauseItsEfsText, false));
            }
            catch (IOException error) when (IsSharing(error))
            {
                if (attempts++ < 2) { job.Token.WaitHandle.WaitOne(40); continue; }
                var decision = job.Ask(new ErrorRequest(JobsMsg.StorageChangeBlocked, JobsMsg.AnotherOpenOwnerBlockingThisStorage,
                    path, true, "storage-" + job.Request.StorageTransform!.Action + "-sharing"));
                job.Checkpoint();
                if (decision.Action == DecisionAction.Retry) { attempts = 0; continue; }
                throw new StorageInspectionException(new(StorageReasonKind.TransientFailure, SharingSkipped, JobsMsg.ThisItemSkippedAfterSharingConflictText, false));
            }
        }
    }
    internal static bool IsSharing(IOException error) => (error.HResult & 0xffff) is 32 or 33 ||
        error is StorageInspectionException { Problem.Code: "sharing-violation" };
}
