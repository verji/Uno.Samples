var UnoAppManifest = {
    displayName: "VXChat"
}

// Matrix SDK JS interop layer for .NET WASM (Uno Platform)
// Uses the Rust SDK's native timeline listener pattern.
// C# awaits JS Promises that resolve when timeline diffs arrive.

globalThis.MatrixInterop = (function () {
    console.log('[MatrixInterop] Script loaded');
    var sdk = null;
    var client = null;
    var syncService = null;
    var roomListService = null;
    var allRoomsList = null;
    var roomCache = {};
    var roomSubscriptions = {}; // roomId -> {timeline, items, pendingResolve}
    var roomListDirty = false;
    var roomListPendingResolve = null;

    function mapTimelineItem(item, roomId) {
        var evt = item.asEvent ? item.asEvent() : null;
        if (!evt) return null;

        var content = evt.content;
        if (!content) return null;

        var body = '';
        var eventType = 'Message';
        var fileName = null;
        var fileUrl = null;
        var mediaSourceJson = null;
        var threadId = null;
        var threadReplyCount = 0;
        var threadLastReply = null;
        var tag = content.tag || '';

        if (tag === 'RoomMembership' || tag === 'State' || tag === 'CallInvite') {
            return null;
        }

        try {
            if (tag === 'MsgLike') {
                // content.inner.content = MsgLikeContent { kind, reactions, threadRoot, ... }
                var msgLikeContent = (content.inner || {}).content || {};
                var kind = msgLikeContent.kind || {};
                var kindTag = kind.tag || '';

                if (kindTag === 'Message') {
                    // kind.inner.content = MessageContent { body, msgType, isEdited, mentions }
                    var messageContent = (kind.inner || {}).content || {};
                    body = messageContent.body || '[message]';

                    // Check for file attachment via msgType
                    var msgType = messageContent.msgType || {};
                    var msgTypeTag = msgType.tag || '';
                    if (msgTypeTag === 'File' || msgTypeTag === 'Image' || msgTypeTag === 'Audio' || msgTypeTag === 'Video') {
                        eventType = 'FileAttachment';
                        var msgTypeContent = (msgType.inner || {}).content || {};
                        fileName = msgTypeContent.filename || messageContent.body || '[file]';
                        try {
                            var source = msgTypeContent.source;
                            if (source && typeof source.url === 'function') {
                                fileUrl = source.url();
                            } else if (source && source.url) {
                                fileUrl = source.url;
                            }
                            if (source && typeof source.toJson === 'function') {
                                mediaSourceJson = source.toJson();
                            }
                        } catch (_) { }
                    }
                } else if (kindTag === 'Sticker') {
                    body = '[sticker: ' + (kind.inner ? kind.inner.body || '' : '') + ']';
                } else if (kindTag === 'Poll') {
                    body = '[poll: ' + (kind.inner ? kind.inner.question || '' : '') + ']';
                } else if (kindTag === 'Redacted') {
                    body = '[message deleted]';
                } else if (kindTag === 'UnableToDecrypt') {
                    body = '[encrypted message]';
                } else {
                    body = '[' + kindTag + ']';
                }
            } else if (tag === 'UnableToDecrypt') {
                body = '[encrypted message]';
            } else {
                body = '[' + tag + ']';
            }
        } catch (e) {
            body = '[event: ' + e.message + ']';
        }

        // Extract thread info from MsgLike content
        if (tag === 'MsgLike') {
            try {
                var msgLikeContent = (content.inner || {}).content || {};
                threadId = msgLikeContent.threadRoot || null;
                if (msgLikeContent.threadSummary) {
                    try {
                        threadReplyCount = Number(msgLikeContent.threadSummary.numReplies()) || 0;
                    } catch (_) {
                        threadReplyCount = Number(msgLikeContent.threadSummary.numReplies) || 0;
                    }
                }
            } catch (_) { }
        }

        if (!body) body = '[event]';

        var senderId = evt.sender || '?';
        if (typeof senderId === 'object') senderId = senderId.toString ? senderId.toString() : '?';

        var senderName = senderId;
        try {
            var profile = evt.senderProfile;
            if (profile && profile.tag === 'Ready' && profile.inner) {
                senderName = profile.inner.displayName || senderId;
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
            var eotid = evt.eventOrTransactionId;
            if (eotid) {
                if (eotid.tag === 'EventId') {
                    eventId = eotid.inner.eventId;
                } else if (eotid.tag === 'TransactionId') {
                    eventId = eotid.inner.transactionId;
                } else {
                    eventId = crypto.randomUUID();
                }
            } else {
                eventId = crypto.randomUUID();
            }
        } catch (_) {
            eventId = crypto.randomUUID();
        }

        var timestamp = 0;
        try {
            var ts = evt.timestamp;
            timestamp = typeof ts === 'bigint' ? Number(ts) : Number(ts || 0);
        } catch (_) { }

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
            fileName: fileName,
            fileUrl: fileUrl,
            mediaSourceJson: mediaSourceJson,
            threadId: threadId,
            threadReplyCount: threadReplyCount,
            threadLastReply: threadLastReply
        };
    }

    function mapAllItems(items, roomId) {
        var result = [];
        for (var i = 0; i < items.length; i++) {
            try {
                var mapped = mapTimelineItem(items[i], roomId);
                if (mapped) result.push(mapped);
            } catch (_) { }
        }
        return result;
    }

    // Resolve the pending C# awaiter with the current timeline snapshot
    function flushToWaiter(sub, roomId) {
        if (!sub.pendingResolve) return;
        var mapped = mapAllItems(sub.items, roomId);
        var json = JSON.stringify(mapped);
        console.log('[MatrixInterop] Flushing', mapped.length, 'events to C# for', roomId);
        sub.dirty = false;
        sub.lastFlushedCount = sub.items.length;
        sub.pendingResolve(json);
        sub.pendingResolve = null;
    }

    // Debounce: batch rapid-fire diffs (e.g. decryption updates) into one flush
    function scheduleFlush(sub, roomId) {
        if (sub.flushTimer) clearTimeout(sub.flushTimer);
        sub.flushTimer = setTimeout(function () {
            sub.flushTimer = null;
            flushToWaiter(sub, roomId);
        }, 100);
    }

    return {
        _initialized: false,

        initialize: function (homeserverUrl, username, password) {
            var self = this;
            if (self._initialized) return Promise.resolve("true");

            return import('/matrix-sdk/matrix-sdk-bindings.js').then(function (mod) {
                sdk = mod;
                console.log('[MatrixInterop] SDK module loaded, initializing WASM...');
                return sdk.uniffiInitAsync();
            }).then(function () {
                console.log('[MatrixInterop] WASM initialized, building client for', homeserverUrl);
                var store = new sdk.IndexedDbStoreBuilder('vxchat-store');
                var builder = new sdk.ClientBuilder()
                    .homeserverUrl(homeserverUrl)
                    .indexeddbStore(store)
                    .slidingSyncVersionBuilder(sdk.SlidingSyncVersionBuilder.DiscoverNative);
                try { builder = builder.autoEnableBackups(true); } catch(_) { }
                try { builder = builder.autoEnableCrossSigning(true); } catch(_) { }
                return builder.build();
            }).then(function (c) {
                client = c;
                console.log('[MatrixInterop] Client built. Checking for saved session...');
                var savedSession = localStorage.getItem('vxchat-session');
                if (savedSession) {
                    try {
                        var session = JSON.parse(savedSession);
                        console.log('[MatrixInterop] Found saved session for:', session.userId);
                        if (client.restoreSession) {
                            return client.restoreSession(session.raw).then(function() {
                                console.log('[MatrixInterop] Session restored, userId:', client.userId());
                            });
                        }
                    } catch(e) {
                        console.warn('[MatrixInterop] Session restore failed:', e.message);
                        localStorage.removeItem('vxchat-session');
                    }
                }
                console.log('[MatrixInterop] No saved session, logging in as', username);
                return client.login(username, password, 'VXChat-Web', undefined).then(function () {
                    console.log('[MatrixInterop] Login succeeded, userId:', client.userId());
                    try {
                        var session = client.session();
                        if (session) {
                            localStorage.setItem('vxchat-session', JSON.stringify({
                                userId: client.userId(),
                                raw: session
                            }));
                        }
                    } catch(e) {
                        console.warn('[MatrixInterop] Failed to save session:', e.message);
                    }
                }).catch(function (loginErr) {
                    console.error('[MatrixInterop] Login failed:', loginErr.message);
                    return client.login(username, password, undefined, undefined).catch(function (e2) {
                        throw e2;
                    });
                });
            }).then(function () {
                // Build and start the SyncService
                // This creates two sync loops (by design):
                //   1. Main sync — room list + room data
                //   2. Encryption sync — to-device messages, key backup
                var syncBuilder = client.syncService();
                return syncBuilder.finish();
            }).then(function (svc) {
                syncService = svc;

                // Get the RoomListService — configures sliding sync to deliver room data
                // allRooms() sets timeline_limit(1) for room previews
                var rls = syncService.roomListService();
                roomListService = rls;
                console.log('[MatrixInterop] Got RoomListService');

                return rls.allRooms();
            }).then(function (roomList) {
                allRoomsList = roomList;
                console.log('[MatrixInterop] Got allRooms list');

                // Set up entries listener to detect when rooms arrive via sliding sync
                try {
                    var listener = {
                        onUpdate: function (roomEntriesUpdate) {
                            console.log('[MatrixInterop] Room list entries update received');
                            roomListDirty = true;
                            if (roomListPendingResolve) {
                                roomListPendingResolve('true');
                                roomListPendingResolve = null;
                            }
                        }
                    };
                    var entriesStream = allRoomsList.entriesWithDynamicAdapters(200, listener);
                    console.log('[MatrixInterop] Room list entries listener set up');
                } catch (e) {
                    console.warn('[MatrixInterop] Could not set up entries listener:', e.message);
                    // Fallback: poll-based approach via delayed re-fetches from C#
                }

                // Start sync — the RoomListService is already configured
                return syncService.start();
            }).then(function () {
                console.log('[MatrixInterop] Sync started');
                // Wait for e2ee initialization (cross-signing bootstrap, backup setup, recovery setup)
                console.log('[MatrixInterop] Waiting for e2ee initialization...');
                var enc = client.encryption();
                return enc.waitForE2eeInitializationTasks();
            }).then(function () {
                console.log('[MatrixInterop] E2EE initialization complete');
                self._initialized = true;
                console.log('[MatrixInterop] Initialized, userId:', client.userId());
                return "true";
            }).catch(function (e) {
                console.error('[MatrixInterop] Initialize failed:', e.message);
                try {
                    var rooms = client ? client.rooms() : [];
                    if (rooms.length > 0) {
                        self._initialized = true;
                        return "true";
                    }
                } catch (_) { }
                client = null;
                return "false";
            });
        },

        getRooms: function () {
            if (!client || !this._initialized) return '[]';
            try {
                var rooms = client.rooms();
                var result = [];
                roomCache = {};

                for (var i = 0; i < rooms.length; i++) {
                    var room = rooms[i];
                    try {
                        if (room.membership() !== sdk.Membership.Joined) continue;
                        if (room.isSpace()) continue;

                        var roomId = room.id();
                        var roomName = room.displayName() || '(unnamed)';
                        var isDirect = !!room.isDirect();

                        roomCache[roomId] = room;
                        result.push({
                            id: roomId,
                            name: roomName,
                            isDirect: isDirect,
                            unreadCount: 0
                        });
                    } catch (e) {
                        console.warn('[MatrixInterop] Error reading room:', e);
                    }
                }

                console.log('[MatrixInterop] Returning', result.length, 'rooms');
                return JSON.stringify(result);
            } catch (e) {
                console.error('[MatrixInterop] getRooms failed:', e);
                return '[]';
            }
        },

        // C# awaits this. Resolves when room list entries change (new rooms arrive via sliding sync).
        waitForRoomListUpdate: function () {
            if (roomListDirty) {
                roomListDirty = false;
                return Promise.resolve('true');
            }
            return new Promise(function (resolve) {
                roomListPendingResolve = resolve;
            });
        },

        // Subscribe to a room's timeline. Sets up the Rust SDK listener.
        // Returns a Promise that resolves with the initial timeline snapshot.
        subscribeToRoom: function (roomId) {
            if (!client) return Promise.resolve('[]');

            // Clean up previous subscription for this room
            this.unsubscribeFromRoom(roomId);

            var room = roomCache[roomId];
            if (!room) {
                try { room = client.getRoom(roomId); } catch (_) { }
            }
            if (!room) return Promise.resolve('[]');

            console.log('[MatrixInterop] Subscribing to room:', roomId);

            // Tell sliding sync to deliver full data for this room
            // (allRooms() only sets timeline_limit(1) for previews)
            var subscribePromise = Promise.resolve();
            if (roomListService) {
                try {
                    subscribePromise = roomListService.subscribeToRooms([roomId]).catch(function (e) {
                        console.warn('[MatrixInterop] subscribeToRooms failed:', e.message);
                    });
                } catch (e) {
                    console.warn('[MatrixInterop] subscribeToRooms sync error:', e.message);
                }
            }

            return subscribePromise.then(function () {
                return room.timeline();
            }).then(function (timeline) {
                var sub = {
                    timeline: timeline,
                    items: [],
                    pendingResolve: null,
                    flushTimer: null,
                    lastFlushedCount: 0,  // track item count at last flush
                    dirty: false          // true if diffs arrived since last flush
                };

                var listener = {
                    onUpdate: function (diffs) {
                        try {
                            if (!Array.isArray(diffs)) diffs = [diffs];
                            var structural = false; // items added/removed/reordered
                            for (var d = 0; d < diffs.length; d++) {
                                var change = diffs[d];
                                var tag = change.tag;
                                var inner = change.inner || {};

                                if (tag === 'Reset') {
                                    sub.items = Array.from(inner.values || []);
                                    structural = true;
                                } else if (tag === 'PushBack') {
                                    if (inner.value) sub.items.push(inner.value);
                                    structural = true;
                                } else if (tag === 'PushFront') {
                                    if (inner.value) sub.items.unshift(inner.value);
                                    structural = true;
                                } else if (tag === 'Append') {
                                    var vals = inner.values || [];
                                    for (var v = 0; v < vals.length; v++) sub.items.push(vals[v]);
                                    if (vals.length > 0) structural = true;
                                } else if (tag === 'Set') {
                                    // In-place update (decryption, profile) — NOT structural
                                    if (inner.index !== undefined && inner.value) sub.items[inner.index] = inner.value;
                                } else if (tag === 'Insert') {
                                    if (inner.index !== undefined && inner.value) sub.items.splice(inner.index, 0, inner.value);
                                    structural = true;
                                } else if (tag === 'Remove') {
                                    if (inner.index !== undefined) sub.items.splice(inner.index, 1);
                                    structural = true;
                                } else if (tag === 'Clear') {
                                    sub.items = [];
                                    structural = true;
                                }
                            }
                            // If waiting for initial load to settle, any diff counts
                            if (sub.initialLoadResolve) {
                                sub.initialLoadResolve();
                                sub.initialLoadResolve = null;
                            }
                            // Mark dirty for structural changes AND Set diffs (decryption updates).
                            // Set diffs replace UTD events with decrypted content — must re-render.
                            if (structural || diffs.some(function(d) { return d.tag === 'Set'; })) {
                                sub.dirty = true;
                                if (sub.pendingResolve) {
                                    scheduleFlush(sub, roomId);
                                }
                            }
                        } catch (e) {
                            console.warn('[MatrixInterop] Diff error:', e);
                        }
                    }
                };

                // addListener is async — MUST await it before paginating,
                // otherwise diffs from paginateBackwards are lost (no listener attached yet).
                return timeline.addListener(listener).then(function (handle) {
                    sub.listenerHandle = handle;
                    var itemsAfterReset = sub.items.length;
                    console.log('[MatrixInterop] Listener attached, items from Reset:', itemsAfterReset);

                    roomSubscriptions[roomId] = sub;

                    // Paginate backwards until we hit the start or have ~50 messages.
                    // WASM SDK returns partial batches per call, so we must loop.
                    function paginate(attempt) {
                        var countBefore = sub.items.length;
                        return timeline.paginateBackwards(50).then(function (hitStart) {
                            console.log('[MatrixInterop] paginateBackwards[' + attempt + ']: hitStart=', hitStart, 'items:', sub.items.length);
                            if (hitStart || sub.items.length >= 60 || attempt >= 3) return;
                            // Wait for diffs to arrive, then paginate again
                            return new Promise(function (r) { setTimeout(r, 200); }).then(function () {
                                // Stop if no new items arrived (avoid infinite loop)
                                if (sub.items.length === countBefore) return;
                                return paginate(attempt + 1);
                            });
                        }).catch(function (e) {
                            console.warn('[MatrixInterop] paginateBackwards error:', e.message);
                        });
                    }
                    return paginate(0).then(function () {
                        // Final settle delay for last batch of diffs
                        return new Promise(function (r) { setTimeout(r, 300); });
                    });
                }).then(function () {
                    sub.dirty = false;
                    sub.lastFlushedCount = sub.items.length;
                    var mapped = mapAllItems(sub.items, roomId);
                    console.log('[MatrixInterop] Initial snapshot:', mapped.length, 'events from', sub.items.length, 'items');
                    return JSON.stringify(mapped);
                });
            }).catch(function (e) {
                console.error('[MatrixInterop] subscribeToRoom failed:', e);
                return '[]';
            });
        },

        // C# awaits this. Resolves when new diffs arrive for the room.
        // If diffs already arrived since last flush, resolves immediately.
        // Returns the full current timeline as JSON.
        waitForTimelineUpdate: function (roomId) {
            var sub = roomSubscriptions[roomId];
            if (!sub) return Promise.resolve('[]');

            // If items changed since last flush, resolve immediately
            if (sub.dirty) {
                var mapped = mapAllItems(sub.items, roomId);
                var json = JSON.stringify(mapped);
                console.log('[MatrixInterop] Immediate flush:', mapped.length, 'events (dirty) for', roomId);
                sub.dirty = false;
                sub.lastFlushedCount = sub.items.length;
                return Promise.resolve(json);
            }

            return new Promise(function (resolve) {
                sub.pendingResolve = resolve;
            });
        },

        unsubscribeFromRoom: function (roomId) {
            var sub = roomSubscriptions[roomId];
            if (sub) {
                console.log('[MatrixInterop] Unsubscribing from room:', roomId);
                if (sub.flushTimer) clearTimeout(sub.flushTimer);
                // Resolve any pending waiter so C# doesn't hang
                if (sub.pendingResolve) {
                    sub.pendingResolve('[]');
                    sub.pendingResolve = null;
                }
                try {
                    if (sub.timeline && sub.timeline.uniffiDestroy) {
                        sub.timeline.uniffiDestroy();
                    }
                } catch (_) { }
                delete roomSubscriptions[roomId];
            }
        },

        getRecoveryState: function () {
            if (!client) return 'Unknown';
            try {
                var enc = client.encryption();
                var state = enc.recoveryState();
                var stateMap = { 0: 'Unknown', 1: 'Enabled', 2: 'Disabled', 3: 'Incomplete' };
                return stateMap[state] || (typeof state === 'string' ? state : 'Unknown');
            } catch (e) {
                return 'Unknown';
            }
        },

        recover: function (recoveryKey) {
            if (!client) return Promise.resolve("false");
            try {
                var enc = client.encryption();
                console.log('[MatrixInterop] Recovery state BEFORE recover():', this.getRecoveryState());
                return enc.recover(recoveryKey).then(function () {
                    var stateAfter = enc.recoveryState();
                    console.log('[MatrixInterop] Recovery state AFTER recover():', stateAfter);
                    // Check backup state
                    try {
                        var backups = enc.backupState();
                        console.log('[MatrixInterop] Backup state after recover:', backups);
                    } catch(be) {
                        console.log('[MatrixInterop] Could not get backup state:', be.message);
                    }
                    return "true";
                }).catch(function (e) {
                    console.error('[MatrixInterop] recover failed:', e.message || e);
                    return "false";
                });
            } catch (e) {
                return Promise.resolve("false");
            }
        },

        downloadMedia: function (mediaSourceJson, fileName) {
            if (!client || !sdk) return Promise.resolve("false");
            try {
                var source = sdk.MediaSource.fromJson(mediaSourceJson);
                return client.getMediaContent(source).then(function (bytes) {
                    // Convert to blob and trigger browser download
                    var blob = new Blob([bytes], { type: 'application/octet-stream' });
                    var url = URL.createObjectURL(blob);
                    var a = document.createElement('a');
                    a.href = url;
                    a.download = fileName || 'download';
                    document.body.appendChild(a);
                    a.click();
                    document.body.removeChild(a);
                    setTimeout(function () { URL.revokeObjectURL(url); }, 5000);
                    return "true";
                }).catch(function (e) {
                    console.error('[MatrixInterop] downloadMedia failed:', e.message || e);
                    return "false";
                });
            } catch (e) {
                console.error('[MatrixInterop] downloadMedia error:', e.message || e);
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
