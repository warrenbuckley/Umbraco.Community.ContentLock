import { UMB_DOCUMENT_ENTITY_TYPE, UMB_DOCUMENT_USER_PERMISSION_CONDITION_ALIAS, UMB_USER_PERMISSION_DOCUMENT_UPDATE } from "@umbraco-cms/backoffice/document";
import { LockDocumentEntityAction } from "./lock.document.entityaction";
import { UnlockDocumentEntityAction } from "./unlock.document.entityaction";
import { CONTENTLOCK_SHOW_LOCK_CONDITION_ALIAS } from "../conditions/ShowLock.Condition";
import { CONTENTLOCK_SHOW_UNLOCK_CONDITION_ALIAS } from "../conditions/ShowUnlock.Condition";

export const manifests: Array<UmbExtensionManifest> = [
  {
    name: '[Content Lock] Lock Document Entity Action',
    alias: 'contentlock.entityaction.document.lock',
    type: 'entityAction',
    kind: 'default',
    api: LockDocumentEntityAction,
    weight: 401,
    meta: {
      label: 'Lock Document',
      icon: 'icon-combination-lock',
    },
    forEntityTypes: [ UMB_DOCUMENT_ENTITY_TYPE ],
    conditions: [
      {
        alias: CONTENTLOCK_SHOW_LOCK_CONDITION_ALIAS // Node is unlocked
      },
      {
        alias: UMB_DOCUMENT_USER_PERMISSION_CONDITION_ALIAS,
        allOf: [UMB_USER_PERMISSION_DOCUMENT_UPDATE]
      },
      {
        alias: "Umb.Condition.EntityIsNotTrashed"
      }
    ]
  },
  {
    name: '[Content Lock] Unlock Document Entity Action',
    alias: 'contentlock.entityaction.document.unlock',
    type: 'entityAction',
    kind: 'default',
    api: UnlockDocumentEntityAction,
    weight: 401,
    meta: {
      label: 'Unlock Document',
      icon: 'icon-combination-lock-open',
    },
    forEntityTypes: [ UMB_DOCUMENT_ENTITY_TYPE ],
    conditions: [
      {
        alias: CONTENTLOCK_SHOW_UNLOCK_CONDITION_ALIAS // Node is locked AND node is NOT locked by you
      },
      {
        alias: "Umb.Condition.EntityIsNotTrashed"
      }
    ]
  }
];
