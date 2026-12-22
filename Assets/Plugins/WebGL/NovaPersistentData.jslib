mergeInto(LibraryManager.library, {
  NovaSyncPersistentData: function (gameObjectNamePtr, callbackNamePtr) {
    var gameObjectName = UTF8ToString(gameObjectNamePtr);
    var callbackName = UTF8ToString(callbackNamePtr);
    FS.syncfs(false, function (error) {
      if (error) {
        SendMessage(gameObjectName, callbackName, error.message || String(error));
      } else {
        SendMessage(gameObjectName, callbackName, "");
      }
    });
  }
});
