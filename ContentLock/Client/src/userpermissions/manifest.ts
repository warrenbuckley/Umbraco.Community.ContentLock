import { UMB_DOCUMENT_ENTITY_TYPE } from "@umbraco-cms/backoffice/document";

/** Matches ContentLock.Constants.LockPermission on the server. */
export const CONTENTLOCK_LOCK_PERMISSION = 'ContentLock.Lock';

/** Matches ContentLock.Constants.Permission (Unlocker) on the server. */
export const CONTENTLOCK_UNLOCKER_PERMISSION = 'ContentLock.Unlocker';

export const manifests: Array<UmbExtensionManifest> = [
  {
    name: '[Content Lock] Lock User Permission',
    alias: 'ContentLock.UserPermission.Lock',
    type: 'entityUserPermission',
    forEntityTypes: [UMB_DOCUMENT_ENTITY_TYPE],
    weight: -999, // Listed before Unlocker
    meta: {
        verbs: [CONTENTLOCK_LOCK_PERMISSION], // The key saved on the user group, and checked by the server and the ShowLock condition
        group: 'contentLock', // This then turns into a localization key #actionCategories_contentLock
        label: '#contentLockPermission_lockLabel',
        description: '#contentLockPermission_lockDescription'
    }
  },
  {
    name: '[Content Lock] User Permission',
    alias: 'ContentLock.UserPermission',
    type: 'entityUserPermission',
    forEntityTypes: [UMB_DOCUMENT_ENTITY_TYPE],
    weight: -1000,
    meta: {
        verbs: [CONTENTLOCK_UNLOCKER_PERMISSION], // This is key persissted back to server & what we look up in a manifest condition or on the user itself
        group: 'contentLock', // This then turns into a localization key #actionCategories_contentLock
        label: '#contentLockPermission_label',
        description: '#contentLockPermission_description'
    }
  }
];
