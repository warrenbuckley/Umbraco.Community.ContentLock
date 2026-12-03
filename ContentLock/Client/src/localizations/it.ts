export default {
    contentLockDashboard: {
        label: 'Blocco contenuti',
        pageNameHeader: 'Nome della pagina',
        contentTypeHeader: 'Tipo di contenuto',
        checkedOutByHeader: 'Bloccato da',
        checkedOutAtHeader: 'Bloccato il',
        lastEditedHeader: 'Ultima modifica',
        unlockAction: 'Sblocca',
        pagesCheckedOutTitle: 'Pagine bloccate',
        noLocks: 'No locks',
        noLocksMessage: '🎉 Zip, zero, nada'
    },
    contentLockFooterApp: {
        lockedByYou: 'Questa pagina è bloccata da te',
        lockedByAnother: 'Questa pagina è bloccata da {0}',
    },
    contentLockNotification: {
        lockedHeader: 'Contenuto bloccato',
        lockedMessage: 'Il documento è stato bloccato per permetterti di modificarlo.',
        unlockedHeader: 'Contenuto sbloccato',
        unlockedMessage: 'Il documento è stato sbloccato per consentire ad altri utenti di modificarlo.',
        bulkUnlockHeader: 'Contenuto sbloccato',
        bulkUnlockMessage: 'Il contenuto selezionato è stato sbloccato con successo',
        unlockedByOtherHeader: 'Blocco rimosso',
        unlockedByOtherMessage: '{0} ha sbloccato questa pagina. Le tue modifiche non sono più protette.',
    },
    contentLockPermission: {
        group: 'Content Lock', // TODO: Currently not used in Umbraco but added for future use
        label: 'Unlocker',
        description: 'Consente al gruppo di utenti di sbloccare un documento bloccato da un altro utente.',
    },
    contentLockUsersModal: {
        modalHeader: 'Who\'s online?',
        listOfUsers: 'Online Users',
        youLabel: 'Voi',
    },
    contentUpdatedModal: {
        modalHeader: 'Contenuto aggiornato',
        modalContent: 'Questa pagina è stata salvata da un altro utente. Ricaricala per vedere la versione più recente.',
        reload: 'Ricarica',
    },
    actionCategories: {
        contentLock: "Content Lock"
    },
    contentLockCall: {
        callButton: 'Call',
        busyIndicator: 'On a call',
        incoming: 'Incoming call',
        accept: 'Accept',
        decline: 'Decline',
        hangUp: 'Hang Up',
        mute: 'Mute',
        unmute: 'Unmute',
        deviceSettings: 'Audio devices',
        microphone: 'Microphone',
        speaker: 'Speaker',
        callEnded: 'Call ended',
        callDeclined: '{0} declined the call',
        callBusy: '{0} is currently on another call',
        callFailed: 'Call failed to connect',
        calling: 'Calling',
        missedCall: 'Missed call',
        missedCallFrom: '{0} tried to call you',
    }
};
 