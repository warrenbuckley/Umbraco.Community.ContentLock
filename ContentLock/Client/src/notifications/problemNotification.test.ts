import { expect } from '@open-wc/testing';
import { problemNotification } from './problemNotification.js';
import en from '../localizations/en.js';
import type { ProblemDetailResponse } from '../interfaces/ProblemDetailResponse.js';

/**
 * A stand-in for UmbLocalizationController: looks keys up in en.ts and fills {0}, {1}… placeholders,
 * so the tests check the real English text.
 */
const localize = {
    term(key: string, ...args: unknown[]): string {
        const [section, name] = key.split('_');
        const text = (en as Record<string, Record<string, string>>)[section]?.[name];
        if (text === undefined) return `[missing ${key}]`;
        return text.replace(/\{(\d+)\}/g, (_, i) => String(args[Number(i)]));
    },
};

const problem = (overrides: Partial<ProblemDetailResponse>): ProblemDetailResponse => ({
    type: 'about:blank',
    title: 'Server title',
    detail: 'Server detail',
    status: 400,
    ...overrides,
});

describe('problemNotification()', () => {
    it('shows the lock limit message with the limit', () => {
        const result = problemNotification(problem({ type: 'ContentLock.LockLimitReached', maxLocksPerUser: 3 }), localize);
        expect(result.headline).to.equal('Lock limit reached');
        expect(result.message).to.contain('You can lock up to 3 pages');
    });

    it('explains that locking needs the Lock permission', () => {
        const result = problemNotification(problem({ type: 'ContentLock.LockDenied' }), localize);
        expect(result.headline).to.equal("Can't lock page");
        expect(result.message).to.contain('Lock permission');
    });

    it('names who holds the lock when the page is already locked', () => {
        const result = problemNotification(problem({ type: 'ContentLock.AlreadyLocked', lockedBy: 'Bob' }), localize);
        expect(result.headline).to.equal('Page already locked');
        expect(result.message).to.contain('locked by Bob');
    });

    it('names who holds the lock when unlocking is denied', () => {
        const result = problemNotification(problem({ type: 'ContentLock.UnlockDenied', lockedBy: 'Bob' }), localize);
        expect(result.headline).to.equal("Can't unlock page");
        expect(result.message).to.contain('locked by Bob');
        expect(result.message).to.contain('Unlocker permission');
    });

    it('explains when the page is not locked', () => {
        const result = problemNotification(problem({ type: 'ContentLock.NotLocked' }), localize);
        expect(result.headline).to.equal('Page not locked');
    });

    it('explains that bulk unlock needs the Unlocker permission', () => {
        const result = problemNotification(problem({ type: 'ContentLock.BulkUnlockDenied' }), localize);
        expect(result.headline).to.equal("Can't unlock pages");
        expect(result.message).to.contain('Unlocker permission');
    });

    it('never shows an unresolved localization key', () => {
        for (const type of ['ContentLock.LockLimitReached', 'ContentLock.AlreadyLocked', 'ContentLock.UnlockDenied',
            'ContentLock.NotLocked', 'ContentLock.BulkUnlockDenied']) {
            const result = problemNotification(problem({ type, lockedBy: 'Bob', maxLocksPerUser: 2 }), localize);
            expect(`${result.headline} ${result.message}`, type).not.to.contain('[');
        }
    });

    it('falls back to what the server sent for other errors', () => {
        const result = problemNotification(problem({ type: 'Something.Else' }), localize);
        expect(result).to.deep.equal({ headline: 'Server title', message: 'Server detail' });
    });
});
