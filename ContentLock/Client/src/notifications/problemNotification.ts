import type { ProblemDetailResponse } from '../interfaces/ProblemDetailResponse';

/** The part of UmbLocalizationController this needs (keeps it easy to unit test). */
interface Localizer {
    term(key: string, ...args: unknown[]): string;
}

/**
 * Turns an error from the ContentLock API into notification text for the current user's language.
 *
 * The server sends a ProblemDetails `type` (ContentLock.Constants.ProblemTypes) for each known error, and
 * the text comes from the backoffice localizations, falling back to English. For any other error, the
 * server's own `title` and `detail` are shown.
 */
export function problemNotification(problem: ProblemDetailResponse, localize: Localizer): { headline: string; message: string } {
    const text = (name: string, ...args: unknown[]) => ({
        headline: localize.term(`contentLockNotification_${name}Header`),
        message: localize.term(`contentLockNotification_${name}Message`, ...args),
    });

    switch (problem.type) {
        case 'ContentLock.LockLimitReached':
            return text('lockLimitReached', problem.maxLocksPerUser);
        case 'ContentLock.LockDenied':
            return text('lockDenied');
        case 'ContentLock.AlreadyLocked':
            return text('alreadyLocked', problem.lockedBy);
        case 'ContentLock.UnlockDenied':
            return text('unlockDenied', problem.lockedBy);
        case 'ContentLock.NotLocked':
            return text('notLocked');
        case 'ContentLock.BulkUnlockDenied':
            return text('bulkUnlockDenied');
        default:
            return { headline: problem.title, message: problem.detail };
    }
}
