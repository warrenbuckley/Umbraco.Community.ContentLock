import { UmbControllerHost } from "@umbraco-cms/backoffice/controller-api";
import { UmbEntityActionArgs, UmbEntityActionBase } from "@umbraco-cms/backoffice/entity-action";
import { UMB_NOTIFICATION_CONTEXT, UmbNotificationContext } from "@umbraco-cms/backoffice/notification";
import { ContentLockService } from "../api";
import { ProblemDetailResponse } from "../interfaces/ProblemDetailResponse";
import { UmbLocalizationController } from "@umbraco-cms/backoffice/localization-api";

// Matches ContentLock.Constants.ProblemTypes.LockLimitReached on the server
const LOCK_LIMIT_REACHED = 'ContentLock.LockLimitReached';

export class LockDocumentEntityAction extends UmbEntityActionBase<never> {
    
    #notificationCtx?: UmbNotificationContext;

    // Create a new instance of the controller and attach it to the element
    #localize = new UmbLocalizationController(this);

    constructor(host: UmbControllerHost, args: UmbEntityActionArgs<never>) {
        super(host, args);

        this.getContext(UMB_NOTIFICATION_CONTEXT).then((notificationCtx) => {
            this.#notificationCtx = notificationCtx;
        });
    }

    async execute() {
        if (!this.args.unique) {
            throw new Error('The document unique identifier is missing');
        }

        // Make API call
        const { data, error } = await ContentLockService.lockContent({
            path: {
                key: this.args.unique
            }
        });

        if(error) {
            const errorResponse = error as ProblemDetailResponse;

            // Known error types get a localized message; anything else shows what the server sent
            if (errorResponse.type === LOCK_LIMIT_REACHED) {
                this.#notificationCtx?.peek('danger', {
                    data: {
                        headline: this.#localize.term('contentLockNotification_lockLimitReachedHeader'),
                        message: this.#localize.term('contentLockNotification_lockLimitReachedMessage', errorResponse.maxLocksPerUser)
                    }
                });
                return;
            }

            this.#notificationCtx?.peek('danger', {
                data: {
                    headline: errorResponse.title,
                    message: errorResponse.detail
                }
            });

            return;
        }

        // ContentLock:LockLimit:WhenLimitReached = ReleaseOldest may have released older locks to make room
        const releasedNames = data?.releasedLocks?.map((released) => released.nodeName) ?? [];
        if (releasedNames.length > 0) {
            this.#notificationCtx?.peek('warning', {
                data: {
                    headline: this.#localize.term('contentLockNotification_oldestLockReleasedHeader'),
                    message: this.#localize.term('contentLockNotification_oldestLockReleasedMessage', releasedNames.join(', '))
                }
            });
        }

        // Success notification
        this.#notificationCtx?.peek('positive', {
            data: {
                headline: this.#localize.term('contentLockNotification_lockedHeader'),
                message: this.#localize.term('contentLockNotification_lockedMessage')
            }
        });
    }
}