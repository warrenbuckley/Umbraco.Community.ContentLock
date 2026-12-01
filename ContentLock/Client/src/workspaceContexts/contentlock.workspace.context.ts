import { UmbContextBase } from '@umbraco-cms/backoffice/class-api';
import { UmbContextToken } from '@umbraco-cms/backoffice/context-api';
import { type UmbControllerHost } from '@umbraco-cms/backoffice/controller-api';
import { UMB_DOCUMENT_WORKSPACE_CONTEXT, UmbDocumentVariantModel, UmbDocumentWorkspaceContext } from '@umbraco-cms/backoffice/document';
import { observeMultiple, UmbBooleanState, UmbStringState } from '@umbraco-cms/backoffice/observable-api';
import { UmbEntityUnique } from '@umbraco-cms/backoffice/entity';
import ContentLockSignalrContext, { CONTENTLOCK_SIGNALR_CONTEXT } from '../globalContexts/contentlock.signalr.context';
import { UMB_CURRENT_USER_CONTEXT } from '@umbraco-cms/backoffice/current-user';
import { UMB_CONFIRM_MODAL, umbOpenModal } from '@umbraco-cms/backoffice/modal';
import { UmbLocalizationController } from '@umbraco-cms/backoffice/localization-api';
import { UmbVariantId } from '@umbraco-cms/backoffice/variant';

export class ContentLockWorkspaceContext extends UmbContextBase {

    #docWorkspaceCtx?: UmbDocumentWorkspaceContext;
    #unique: UmbEntityUnique | undefined;
    #variants: UmbDocumentVariantModel[] = [];
  
    #isLocked = new UmbBooleanState(false);
    isLocked = this.#isLocked.asObservable();

    #isLockedBySelf = new UmbBooleanState(false);
    isLockedBySelf = this.#isLockedBySelf.asObservable();

    #lockedByName = new UmbStringState('');
    lockedByName = this.#lockedByName.asObservable();

    #signalRContext?: ContentLockSignalrContext;

    #currentUserKey?: string;

    #localize = new UmbLocalizationController(this);

    #handledReloadAt = Date.now();
    #reloadPromptOpen = false;

	constructor(host: UmbControllerHost) {
		super(host, CONTENTLOCK_WORKSPACE_CONTEXT.toString());

        this.consumeContext(CONTENTLOCK_SIGNALR_CONTEXT, (signalRContext) => {
           this.#signalRContext = signalRContext;
           this.checkContentLockState();
        });

        this.consumeContext(UMB_CURRENT_USER_CONTEXT, (currentUserCtx) => {
            this.observe(currentUserCtx?.unique, (currentUserKey) => {
                this.#currentUserKey = currentUserKey;

                this.checkContentLockState();
            });
        });

        this.consumeContext(UMB_DOCUMENT_WORKSPACE_CONTEXT, (docWorkspaceCtx) => {
            this.#docWorkspaceCtx = docWorkspaceCtx;

            this.#docWorkspaceCtx?.observe(observeMultiple([this.#docWorkspaceCtx?.unique, this.#docWorkspaceCtx?.variants]), ([unique, variants]) => {
                // suggestReload replays its last event on every subscribe; only saves after this node was opened may prompt
                if (unique !== this.#unique) this.#handledReloadAt = Date.now();
                this.#unique = unique;
                this.#variants = variants;
                this.checkContentLockState();
            });
        });
	}

    public async checkContentLockState() {
        if(!this.#unique) return;
        if(!this.#currentUserKey) return;

        if (this.#signalRContext) {

            this.observe(this.#signalRContext.suggestReload, (evt) => {
                if (!evt || evt.at <= this.#handledReloadAt || evt.contentKey !== this.#unique?.toString()) return;
                this.#handledReloadAt = evt.at;

                // Never the lock holder: a reload would discard their unsaved edits
                if (this.#reloadPromptOpen || this.getIsLockedBySelf()) return;
                if (evt.changedByKey?.toLowerCase() === this.#currentUserKey?.toLowerCase()) return;

                this.#reloadPromptOpen = true;
                umbOpenModal(this, UMB_CONFIRM_MODAL, {
                    data: {
                        headline: this.#localize.term('contentUpdatedModal_modalHeader'),
                        content: this.#localize.term('contentUpdatedModal_modalContent'),
                        color: 'positive',
                        confirmLabel: this.#localize.term('contentUpdatedModal_reload'),
                    }
                })
                .then(async () => {
                    // This will reload the entire page, so the user can see the latest version of the content
                    // Might be nice if we can just ask a context to reload the node or something?

                    // There is reload on Workspace context
                    if (this.#unique?.toString() === evt.contentKey) await this.#docWorkspaceCtx?.reload();
                })
                .catch(() => {
                    // Do nothing if the user cancels the modal or presses escape etc
                })
                .finally(() => { this.#reloadPromptOpen = false; });
            }, 'contentLockSuggestReload');

            // Observe the 3 states from the SignalR context
            // isLocked: boolean - Is the item locked by anyone
            // isLockedBySelf: boolean - Is the item locked by the current user
            // lockInfo: object - Contains the lock info, including who locked it
            this.observe(observeMultiple([
                this.#signalRContext.isNodeLocked(this.#unique.toString()),
                this.#signalRContext.isNodeLockedByMe(this.#unique.toString(), this.#currentUserKey),
                this.#signalRContext.getLock(this.#unique.toString())
            ]), ([isLocked, isLockedBySelf, lockInfo]) => {

                // Set the observables
                this.setIsLocked(isLocked);
                this.setIsLockedBySelf(isLockedBySelf);
                if (lockInfo) {
                    this.setLockedByName(lockInfo.checkedOutBy);
                }

                if(isLocked && isLockedBySelf === false){
                    // Page is locked by someone else - set the propertyWriteGuard
                    this.#docWorkspaceCtx?.propertyWriteGuard.addRule({
                        unique: `ContentLock-${this.#unique!.toString()}`,
                        permitted: false,
                        message: `This page is locked by ${lockInfo?.checkedOutBy}`
                    });

                    // Set the read only state of the document for ALL culture & segment variant combinations
                    // Even documents without a variant will have a default variant with the culture and segment set to null
                    const rules = this.#variants.map(variant => ({
                        unique: `${this.#unique!.toString()}-${variant.culture}`,
                        variantId: new UmbVariantId(variant.culture, variant.segment),
                        permitted: true, // This seems really weird and backwards to me
                        message: `This page is locked by ${lockInfo?.checkedOutBy}`
                    }));
                    this.#docWorkspaceCtx?.readOnlyGuard.addRules(rules);
                }
                else {
                    // Page is not locked or its locked by self - remove the readonly (propertyWriteGuard)
                    this.#docWorkspaceCtx?.propertyWriteGuard.removeRule(`ContentLock-${this.#unique!.toString()}`);

                    // Same for the read only state of the document for ALL culture & segment variant combinations
                    const ruleKeys = this.#variants.map(variant => `${this.#unique!.toString()}-${variant.culture}`);
                    this.#docWorkspaceCtx?.readOnlyGuard.removeRules(ruleKeys);
                }

            }, 'contentLockLockState');
        }
    }
    
	public getIsLocked() {
		return this.#isLocked.getValue();
	}
	
	public setIsLocked(isLocked: boolean) {
		this.#isLocked.setValue(isLocked);
	}

    public getIsLockedBySelf() {
		return this.#isLockedBySelf.getValue();
	}
	
	public setIsLockedBySelf(isLockedBySelf: boolean) {
		this.#isLockedBySelf.setValue(isLockedBySelf);
	}

    public getLockedByName() {
		return this.#lockedByName.getValue();
	}
	
	public setLockedByName(lockedBy: string) {
		this.#lockedByName.setValue(lockedBy);
	}
}

// Declare a api export, so Extension Registry can initialize this class:
export const api = ContentLockWorkspaceContext;

// Declare a Context Token that other elements can use to request the WorkspaceContextCounter:
export const CONTENTLOCK_WORKSPACE_CONTEXT = new UmbContextToken<ContentLockWorkspaceContext>('UmbWorkspaceContext', 'contentlock.workspacecontext');