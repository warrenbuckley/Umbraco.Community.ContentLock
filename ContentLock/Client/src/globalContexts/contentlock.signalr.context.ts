import { UmbContextBase } from "@umbraco-cms/backoffice/class-api";
import * as signalR from "@microsoft/signalr";
import { UmbContextToken } from "@umbraco-cms/backoffice/context-api";
import { UmbControllerHost } from "@umbraco-cms/backoffice/controller-api";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { ContentLockOverviewItem } from "../api";
import { observeMultiple, UmbArrayState, UmbObjectState } from "@umbraco-cms/backoffice/observable-api";
import { ContentLockOptions } from "../interfaces/ContentLockOptions";
import { debounceTime, map } from "@umbraco-cms/backoffice/external/rxjs";
import { SignalrLogger } from "./signalr.logger";
import { UMB_ACTION_EVENT_CONTEXT, UmbActionEventContext } from "@umbraco-cms/backoffice/action";
import { UmbRequestReloadStructureForEntityEvent } from "@umbraco-cms/backoffice/entity-action";
import { UMB_DOCUMENT_ENTITY_TYPE } from "@umbraco-cms/backoffice/document";

export default class ContentLockSignalrContext extends UmbContextBase
{
    #CONTENT_LOCK_HUB_URL = '/umbraco/ContentLockHub';

    // Public for invoking hub methods only; subscribe to hub events through addSignalRHandler(), never .on()
    public signalrConnection? : signalR.HubConnection;

    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    #pendingHandlers: Array<{ event: string; handler: (...args: any[]) => void }> = [];

    #contentLocks = new UmbArrayState<ContentLockOverviewItem>([], (item) => item.key);
    
    #connectedBackofficeUserKeys = new UmbArrayState<string>([], (item) => item);

    #inCallUserKeys = new UmbArrayState<string>([], (item) => item);

    // 'at' keeps identical repeated events distinct (a state only emits changes) and lets observers skip replays
    #lockUnlockedByUser = new UmbObjectState<{ contentKey: string; unlockedByName: string; unlockedByKey: string; at: number } | undefined>(undefined);
    public lockUnlockedByUser = this.#lockUnlockedByUser.asObservable();

    #suggestReload = new UmbObjectState<{ contentKey: string; changedByKey: string; at: number } | undefined>(undefined);
    public suggestReload = this.#suggestReload.asObservable();

    #contentLockOptions = new UmbObjectState<ContentLockOptions>(
        {
            signalRClientLogLevel: 'Info',
            onlineUsers: {
                enable: true,
                sounds: {
                    enable: true,
                    loginSound: '/App_Plugins/ContentLock/sounds/login.mp3',
                    logoutSound: '/App_Plugins/ContentLock/sounds/logout.mp3',
                }
            },
            webRTC: {
                enable: true,
                stunServers: [
                    'stun:stun.l.google.com:19302',
                    'stun:stun.cloudflare.com:3478'
                ],
                ringTimeoutSeconds: 20,
                sounds: {
                    ringbackSound: '/App_Plugins/ContentLock/sounds/ringtone.mp3',
                    ringSound: '/App_Plugins/ContentLock/sounds/ringtone.mp3',
                }
            },
            autoLock: {
                enable: false,
                heartbeatSeconds: 60,
            }
        });

    public contentLocks = this.#contentLocks.asObservable();

    public totalContentLocks = this.#contentLocks.asObservablePart(data => data.length);

    public connectedUserKeys = this.#connectedBackofficeUserKeys.asObservable();

    public totalConnectedUsers = this.#connectedBackofficeUserKeys.asObservablePart(users => users.length);

    public totalConnectedOtherUsers(currentUserKey:string){
        return this.#connectedBackofficeUserKeys.asObservablePart((users) => {
            const otherUsers = users.filter(userKey => userKey !== currentUserKey);
            return otherUsers.length;
        });
    };

    public inCallUserKeys = this.#inCallUserKeys.asObservable();

    public isUserInCall(userKey: string) {
        return this.#inCallUserKeys.asObservablePart((keys) => keys.includes(userKey));
    }

    public contentLockOptions = this.#contentLockOptions.asObservable();

    public EnableWebRTC = this.#contentLockOptions.asObservablePart(options => options.webRTC.enable);
    public EnableAutoLock = this.#contentLockOptions.asObservablePart(options => options.autoLock.enable);
    public AutoLockHeartbeatSeconds = this.#contentLockOptions.asObservablePart(options => options.autoLock.heartbeatSeconds);
    public EnableOnlineUsers = this.#contentLockOptions.asObservablePart(options => options.onlineUsers.enable);
    public EnableSounds = this.#contentLockOptions.asObservablePart(options => options.onlineUsers.sounds.enable);
    public LoginSound = this.#contentLockOptions.asObservablePart(options => options.onlineUsers.sounds.loginSound);
    public LogoutSound = this.#contentLockOptions.asObservablePart(options => options.onlineUsers.sounds.logoutSound);
    public SignalrClientLogLevel = this.#contentLockOptions.asObservablePart(options => options.signalRClientLogLevel)
        .pipe(
            map((logLevel) =>{
                if(!logLevel) {
                    return signalR.LogLevel.Information;
                }

                switch(logLevel.toLocaleLowerCase()){
                    case 'trace': return signalR.LogLevel.Trace;
                    case 'debug': return signalR.LogLevel.Debug;
                    case 'information': return signalR.LogLevel.Information;
                    case 'info': return signalR.LogLevel.Information;
                    case 'warning': return signalR.LogLevel.Warning;
                    case 'warn': return signalR.LogLevel.Warning;
                    case 'error': return signalR.LogLevel.Error;
                    case 'critical': return signalR.LogLevel.Critical;
                    case 'none': return signalR.LogLevel.None;
                    default: return signalR.LogLevel.Information;
                }
            })
        );

    #eventContext?: UmbActionEventContext;

    constructor(host: UmbControllerHost) {
        super(host, CONTENTLOCK_SIGNALR_CONTEXT);

        this.consumeContext(UMB_AUTH_CONTEXT, async (authCtx) => {
            if (!authCtx) {
                console.warn('[Content Lock - SignalR Ctx] Auth context is not available for SignalR connection');
                return;
            }

            this.signalrConnection = new signalR.HubConnectionBuilder()
            .withUrl(this.#CONTENT_LOCK_HUB_URL, { 
                accessTokenFactory: () => authCtx.getLatestToken(),
            })
            .withAutomaticReconnect()
            .configureLogging(new SignalrLogger(this, this.SignalrClientLogLevel))
            .build();

            this.#startHub();
        });

        this.consumeContext(UMB_ACTION_EVENT_CONTEXT, (eventContext) => {
            this.#eventContext = eventContext;
        });
    }

    // The tree's lock sign comes from the server's flag provider, so the item has to be fetched again
    #emitReloadTreeEvent(key: string){
        if(this.#eventContext){
            this.#eventContext.dispatchEvent(new UmbRequestReloadStructureForEntityEvent(
                {
                    unique: key,
                    entityType: UMB_DOCUMENT_ENTITY_TYPE
                }
            ));
        } else{
            console.warn('[Content Lock - SignalR Ctx] Unable to dispatch reload event because UMB_ACTION_EVENT_CONTEXT is not available.');
        }
        
    }

    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    public addSignalRHandler(event: string, handler: (...args: any[]) => void): void {
        if (this.signalrConnection) {
            this.signalrConnection.on(event, handler);
        } else {
            this.#pendingHandlers.push({ event, handler });
        }
    }

    async #startHub() {
        if(this.signalrConnection) {
            for (const { event, handler } of this.#pendingHandlers) {
                this.signalrConnection.on(event, handler);
            }
            this.#pendingHandlers = [];

            this.signalrConnection.on('ReceiveLatestContentLocks', (locks:Array<ContentLockOverviewItem>) => {
                this.#contentLocks.setValue(locks);
            });

            this.signalrConnection.on('AddLockToClients', (contentLockInfo: ContentLockOverviewItem) => {
                this.#contentLocks.appendOne(contentLockInfo);

                this.#emitReloadTreeEvent(contentLockInfo.key);
            });

            this.signalrConnection.on('RemoveLockToClients', (contentKey:string) => {
                this.#contentLocks.removeOne(contentKey);

                this.#emitReloadTreeEvent(contentKey);
            });

            this.signalrConnection.on('RemoveLocksToClients', (contentKeys:Array<string>) => {
                this.#contentLocks.remove(contentKeys);

                for(const key of contentKeys){
                    this.#emitReloadTreeEvent(key);
                }
            });

            this.signalrConnection.on('ReceiveLockUnlockedByUser', (contentKey: string, unlockedByName: string, unlockedByKey: string) => {
                this.#lockUnlockedByUser.setValue({ contentKey, unlockedByName, unlockedByKey, at: Date.now() });
            });

            this.signalrConnection.on('ReceiveSuggestReload', (contentKey: string, changedByKey: string) => {
                this.#suggestReload.setValue({ contentKey, changedByKey, at: Date.now() });
            });

            // Only sent by the E2E test cleanup
            this.signalrConnection.on('RemoveAllLocksToClients', () => {
                this.#contentLocks.setValue([]);
            });

            this.signalrConnection.on('UserConnected', (connectedUserKey:string) => {
                this.#connectedBackofficeUserKeys.appendOne(connectedUserKey);

                this.observe(observeMultiple([this.EnableSounds, this.LoginSound]), ([enableSounds, loginSound]) => {
                    if(enableSounds){
                        // Default sound: https://freesound.org/s/352651/
                        let logonNotify = new Audio(loginSound);
                        logonNotify.play();
                    }
                });
            });

            this.signalrConnection.on('UserDisconnected', (connectedUserKey:string) => {
                this.#connectedBackofficeUserKeys.removeOne(connectedUserKey);

                this.observe(observeMultiple([this.EnableSounds, this.LogoutSound]), ([enableSounds, logoutSound]) => {
                    if(enableSounds){
                        // Default sound: https://freesound.org/s/352651/
                        let logonNotify = new Audio(logoutSound);
                        logonNotify.play();
                    }
                });
            });

            this.signalrConnection.on('ReceiveListOfConnectedUsers', (connectedUsers:string[]) => {
                this.#connectedBackofficeUserKeys.setValue(connectedUsers);
            });

            this.signalrConnection.on('ReceiveLatestOptions', (options:ContentLockOptions) =>{
                this.#contentLockOptions.setValue(options);
            });

            this.signalrConnection.on('ConnectedUsersInCallUpdated', (inCallUserKeys: string[]) => {
                this.#inCallUserKeys.setValue(inCallUserKeys);
            });

            // After all handlers: the hub sends the initial state as soon as the connection starts
            await this.signalrConnection.start();
        }
    }

    public getLock(key: string) {
        return this.#contentLocks.asObservablePart((locks) => {
            const lock = locks.find((lock) => lock.key === key);
            return lock;
        });
    };

    public isNodeLocked(nodeKey:string){
        return this.#contentLocks.asObservablePart((locks) => {
            const lock = locks.find((lock) => lock.key === nodeKey);
            if(lock){
                return true;
            }
            else {
                return false;
            }
        });
    }

    public isNodeLockedByMe(nodeKey: string, currentUserKey: string) {
        return this.#contentLocks.asObservablePart((locks) => {
            const lock = locks.find(lock => lock.key === nodeKey);
            if(!lock){
                return false;
            }
            else if(lock.checkedOutByKey === currentUserKey) {
                return true;
            }
            else {
                return false;
            }
        });
    }

    public userCanSeeCommonActions(nodeKey: string, currentUserKey: string) {
        return observeMultiple([this.isNodeLocked(nodeKey), this.isNodeLockedByMe(nodeKey, currentUserKey)])
            .pipe(
                debounceTime(20),
                map(([isNodeLocked, isNodeLockedByMe]) => {
                    if (isNodeLocked && isNodeLockedByMe) {
                        return true;
                    } else if (isNodeLocked && !isNodeLockedByMe) {
                        return false;
                    } else {
                        return true;
                    }
                })
            );
    }


    override async destroy(): Promise<void> {
        if (this.signalrConnection) {
            await this.signalrConnection.stop();
        }
    }
}

export const CONTENTLOCK_SIGNALR_CONTEXT = new UmbContextToken<ContentLockSignalrContext>('ContentLockSignalRContext');