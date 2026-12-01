window.googleAuth = {
    init: function (clientId, elementId, dotnetRef) {
        let tries = 0;
        const timer = setInterval(function () {
            tries++;
            const el = document.getElementById(elementId);
            if (window.google && google.accounts && google.accounts.id && el) {
                clearInterval(timer);
                google.accounts.id.initialize({
                    client_id: clientId,
                    callback: function (resp) {
                        dotnetRef.invokeMethodAsync('OnGoogleCredential', resp.credential);
                    }
                });
                google.accounts.id.renderButton(el, {
                    theme: 'outline',
                    size: 'large',
                    text: 'continue_with',
                    width: 320
                });
            } else if (tries > 50) {
                clearInterval(timer); // ~10 giây không tải được thì thôi
            }
        }, 200);
    }
};