var UnoAppManifest = {
    displayName: "VXChat"
}

// Load MatrixInterop from wwwroot
;(function() {
    var s = document.createElement('script');
    s.src = '/MatrixInterop.js';
    s.async = false;
    document.head.appendChild(s);
})();
