// Matrix SDK JS interop layer for .NET WASM (Uno Platform)
// Loaded automatically by Uno as a WasmScript via RequireJS
// All methods return strings for WebAssemblyRuntime.InvokeJS compatibility

globalThis.MatrixInterop = (function () {
    console.log('[MatrixInterop] Script loaded');
    var sdk = null;
    var client = null;
    var syncService = null;
    var roomCache = {};

    return {
        _initialized: false,

        initialize: function (homeserverUrl, username, password) {
            var self = this;
            if (self._initialized) return Promise.resolve("true");

            return import('/matrix-sdk/matrix-sdk-bindings.js').then(function (mod) {
                sdk = mod;
                return sdk.uniffiInitAsync();
            }).then(function () {
                var store = new sdk.IndexedDbStoreBuilder('vxchat');
                var builder = new sdk.ClientBuilder()
                    .homeserverUrl(homeserverUrl)
                    .indexeddbStore(store)
                    .slidingSyncVersionBuilder(sdk.SlidingSyncVersionBuilder.DiscoverNative)
                    .autoEnableBackups(true)
                    .autoEnableCrossSigning(true);
                return builder.build();
            }).then(function (c) {
                client = c;
                // Try to restore session from IndexedDB, fall back to fresh login
                return self._restoreOrLogin(username, password);
            }).then(function () {
                var syncBuilder = client.syncService();
                return syncBuilder.finish();
            }).then(function (svc) {
                syncService = svc;
                return syncService.start();
            }).then(function () {
                // Wait for e2ee initialization (cross-signing bootstrap, backup setup, recovery setup)
                console.log('[MatrixInterop] Waiting for e2ee initialization...');
                var enc = client.encryption();
                return enc.waitForE2eeInitializationTasks();
            }).then(function () {
                console.log('[MatrixInterop] E2EE initialization complete');
                self._initialized = true;
                return "true";
            }).catch(function (e) {
                console.error('[MatrixInterop] Initialize failed:', e);
                return "false";
            });
        },

        getRooms: function () {
            if (!client) return '[]';
            try {
                var rooms = client.rooms();
                var result = [];
                roomCache = {};

                for (var i = 0; i < rooms.length; i++) {
                    var room = rooms[i];
                    try {
                        if (room.membership() !== sdk.Membership.Joined) continue;
                        var info = room.roomInfo();
                        if (info.isSpace) continue;

                        roomCache[info.id] = room;

                        result.push({
                            id: info.id,
                            name: info.displayName || '(unnamed)',
                            isDirect: info.isDirect || false,
                            unreadCount: Number(info.numUnreadMessages || 0)
                        });
                    } catch (e) {
                        console.warn('[MatrixInterop] Error reading room:', e);
                    }
                }

                return JSON.stringify(result);
            } catch (e) {
                console.error('[MatrixInterop] getRooms failed:', e);
                return '[]';
            }
        },

        getTimeline: function (roomId) {
            if (!client) return Promise.resolve('[]');

            var room = roomCache[roomId];
            if (!room) {
                try { room = client.getRoom(roomId); } catch (_) { }
            }
            if (!room) return Promise.resolve('[]');

            var self = this;
            return room.timeline().then(function (timeline) {
                // Try to paginate backwards for history
                return timeline.paginateBackwards(50).catch(function () { }).then(function () {
                    return new Promise(function (r) { setTimeout(r, 500); });
                }).then(function () {
                    return timeline;
                });
            }).then(function (timeline) {
                var items = timeline.getItems();
                var events = [];
                for (var i = 0; i < items.length; i++) {
                    try {
                        var mapped = self._mapTimelineItem(items[i], roomId);
                        if (mapped) events.push(mapped);
                    } catch (_) { }
                }
                return JSON.stringify(events);
            }).catch(function (e) {
                console.warn('[MatrixInterop] getTimeline error:', e);
                return '[]';
            });
        },

        _restoreOrLogin: function (username, password) {
            var SESSION_KEY = 'vxchat_session';
            try {
                var saved = localStorage.getItem(SESSION_KEY);
                if (saved) {
                    var session = JSON.parse(saved);
                    console.log('[MatrixInterop] Restoring session for', session.userId);
                    return client.restoreSession(session).then(function () {
                        console.log('[MatrixInterop] Session restored');
                    }).catch(function (e) {
                        console.warn('[MatrixInterop] Session restore failed, logging in fresh:', e);
                        localStorage.removeItem(SESSION_KEY);
                        return client.login(username, password, 'VXChat-Web', undefined).then(function () {
                            var s = client.session();
                            localStorage.setItem(SESSION_KEY, JSON.stringify(s));
                            console.log('[MatrixInterop] Fresh login, session saved');
                        });
                    });
                }
            } catch (e) {
                console.warn('[MatrixInterop] Session parse error:', e);
            }
            return client.login(username, password, 'VXChat-Web', undefined).then(function () {
                try {
                    var s = client.session();
                    localStorage.setItem(SESSION_KEY, JSON.stringify(s));
                    console.log('[MatrixInterop] Fresh login, session saved');
                } catch (e) {
                    console.warn('[MatrixInterop] Could not save session:', e);
                }
            });
        },

        _mapTimelineItem: function (item, roomId) {
            var evt = item.asEvent ? item.asEvent() : null;
            if (!evt) return null;

            var content = evt.content ? evt.content() : null;
            if (!content) return null;

            var body = '';
            var eventType = 'Message';
            var fileName = null;

            // Try to get the content type/tag and filter state events
            try {
                var tag = content.tag || '';
                if (tag === 'RoomMembership' || tag === 'State' || tag === 'CallInvite') {
                    return null;
                }
            } catch (_) { }

            // Try to extract message body from MsgLike content
            try {
                if (typeof content.asMessage === 'function') {
                    var msg = content.asMessage();
                    if (msg) {
                        body = msg.body || '';
                        var msgType = msg.msgtype || '';
                        if (msgType === 'm.file' || msgType === 'm.image' || msgType === 'm.video' || msgType === 'm.audio') {
                            eventType = 'FileAttachment';
                            fileName = msg.filename || msg.body;
                        }
                    }
                } else if (typeof content.body === 'function') {
                    body = content.body();
                } else {
                    body = '[event]';
                }
            } catch (e) {
                // Might be an UTD (unable to decrypt) or other type
                try {
                    body = content.toString ? content.toString() : '[event]';
                } catch (_) {
                    body = '[event]';
                }
            }

            if (!body) body = '[event]';

            var senderId = '?';
            try { senderId = evt.sender ? evt.sender() : '?'; } catch (_) { }

            var senderName = senderId;
            try {
                var profile = evt.senderProfile ? evt.senderProfile() : null;
                if (profile && profile.displayName) {
                    senderName = profile.displayName;
                }
            } catch (_) { }

            var senderInitial = senderName.length > 0 ? senderName[0].toUpperCase() : '?';

            var colors = ['#E91E63', '#9C27B0', '#673AB7', '#3F51B5', '#2196F3',
                '#00BCD4', '#009688', '#4CAF50', '#FF9800', '#FF5722'];
            var hash = 0;
            for (var c = 0; c < senderId.length; c++) {
                hash = ((hash << 5) - hash + senderId.charCodeAt(c)) | 0;
            }
            var senderColor = colors[Math.abs(hash) % colors.length];

            var eventId = '';
            try {
                var eotid = evt.eventOrTransactionId ? evt.eventOrTransactionId() : null;
                eventId = eotid ? eotid.toString() : (crypto.randomUUID ? crypto.randomUUID() : Math.random().toString(36));
            } catch (_) {
                eventId = crypto.randomUUID ? crypto.randomUUID() : Math.random().toString(36);
            }

            var timestamp = 0;
            try { timestamp = Number(evt.timestamp ? evt.timestamp() : 0); } catch (_) { }

            return {
                id: eventId,
                roomId: roomId,
                senderId: senderId,
                senderName: senderName,
                senderInitial: senderInitial,
                senderColor: senderColor,
                timestamp: timestamp,
                eventType: eventType,
                content: body,
                fileName: fileName
            };
        },

        getRecoveryState: function () {
            if (!client) return 'Unknown';
            try {
                var enc = client.encryption();
                var state = enc.recoveryState();
                return state ? state.toString() : 'Unknown';
            } catch (_) {
                return 'Unknown';
            }
        },

        recover: function (recoveryKey) {
            if (!client) return Promise.resolve("false");
            try {
                var enc = client.encryption();
                return enc.recover(recoveryKey).then(function () {
                    return "true";
                }).catch(function (e) {
                    console.error('[MatrixInterop] recover failed:', e);
                    return "false";
                });
            } catch (e) {
                console.error('[MatrixInterop] recover failed:', e);
                return Promise.resolve("false");
            }
        },

        backupExistsOnServer: function () {
            if (!client) return Promise.resolve("false");
            try {
                var enc = client.encryption();
                return enc.backupExistsOnServer().then(function (exists) {
                    return exists ? "true" : "false";
                }).catch(function () {
                    return "false";
                });
            } catch (_) {
                return Promise.resolve("false");
            }
        }
    };
})();
