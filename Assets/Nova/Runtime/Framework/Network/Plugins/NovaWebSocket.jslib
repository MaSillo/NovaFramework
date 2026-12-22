// 每条连接有独立的句柄、状态和字节队列。旧回调仅持有旧记录，不能污染后续连接。
mergeInto(LibraryManager.library, {
  $NovaWSBridge: { next: 0, sessions: {} },

  NovaWSConnect__deps: ['$NovaWSBridge'],
  NovaWSConnect: function (urlPtr) {
    var id;
    do {
      id = NovaWSBridge.next = (NovaWSBridge.next + 1) & 0x7fffffff;
    } while (!id || NovaWSBridge.sessions[id]);

    var item = NovaWSBridge.sessions[id] = {
      socket: null, state: 0, queue: [],
      useWX: typeof wx !== 'undefined' && typeof wx.connectSocket === 'function'
    };
    var opened = function () { if (item.state === 0) item.state = 1; };
    var closed = function () { item.state = -1; };
    var message = function (event) {
      if (item.state !== 1 || !event.data || !event.data.byteLength) return;
      item.queue.push(new Uint8Array(event.data));
    };
    try {
      var url = UTF8ToString(urlPtr);
      if (item.useWX) {
        item.socket = wx.connectSocket({ url: url, success: function () {}, fail: closed });
        item.socket.onOpen(opened);
        item.socket.onClose(closed);
        item.socket.onError(closed);
        item.socket.onMessage(message);
      } else {
        item.socket = new WebSocket(url);
        item.socket.binaryType = 'arraybuffer';
        item.socket.onopen = opened;
        item.socket.onclose = closed;
        item.socket.onerror = closed;
        item.socket.onmessage = message;
      }
    } catch (e) {
      closed();
    }
    return id;
  },

  NovaWSSend__deps: ['$NovaWSBridge'],
  NovaWSSend: function (id, ptr, length) {
    var item = NovaWSBridge.sessions[id];
    if (!item || item.state !== 1) return 0;
    try {
      var copy = new Uint8Array(length);
      copy.set(HEAPU8.subarray(ptr, ptr + length));
      if (item.useWX) {
        item.socket.send({ data: copy.buffer, fail: function () { item.state = -1; } });
      } else {
        item.socket.send(copy.buffer);
      }
      return item.state === 1 ? 1 : 0;
    } catch (e) {
      item.state = -1;
      return 0;
    }
  },

  NovaWSState__deps: ['$NovaWSBridge'],
  NovaWSState: function (id) {
    var item = NovaWSBridge.sessions[id];
    return item ? item.state : -1;
  },

  NovaWSPoll__deps: ['$NovaWSBridge'],
  NovaWSPoll: function (id, bufPtr, maxLength) {
    var item = NovaWSBridge.sessions[id];
    if (!item || !item.queue.length) return 0;
    var chunk = item.queue[0];
    var n = Math.min(chunk.length, maxLength);
    HEAPU8.set(chunk.subarray(0, n), bufPtr);
    if (n === chunk.length) item.queue.shift();
    else item.queue[0] = chunk.subarray(n);
    return n;
  },

  NovaWSClose__deps: ['$NovaWSBridge'],
  NovaWSClose: function (id) {
    var item = NovaWSBridge.sessions[id];
    if (!item) return;
    delete NovaWSBridge.sessions[id];
    item.state = -1;
    item.queue.length = 0;
    var socket = item.socket;
    item.socket = null;
    if (!socket) return;
    try {
      if (item.useWX) socket.close({ code: 1000 });
      else socket.close();
    } catch (e) { /* 可能已经由远端关闭 */ }
  }
});
