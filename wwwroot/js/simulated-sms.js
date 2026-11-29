document.addEventListener("DOMContentLoaded", function () {

    "use strict";

    const phone = document.getElementById(
        "simulatedSmsPhone"
    );

    const codeElement = document.getElementById(
        "simulatedSmsCode"
    );

    if (!phone || !codeElement) return;

    let timer = null;
    let loading = false;

    function hidePhone() {
        phone.hidden = true;
        codeElement.textContent = "------";
    }

    async function loadSms() {

        if (loading) return;

        loading = true;

        try {

            const response = await fetch(
                "/DemoSms/Latest",
                {
                    method: "GET",
                    credentials: "same-origin",
                    cache: "no-store"
                }
            );

            if (
                response.status === 401 ||
                response.status === 404
            ) {
                hidePhone();
                clearInterval(timer);
                return;
            }

            if (!response.ok) {
                hidePhone();
                return;
            }

            const result = await response.json();

            if (!result.available) {
                hidePhone();
                return;
            }

            const expiresAt = new Date(
                result.expiresAt
            ).getTime();

            if (
                !Number.isFinite(expiresAt) ||
                expiresAt <= Date.now()
            ) {
                hidePhone();
                return;
            }

            codeElement.textContent = result.code;

            phone.hidden = false;

        } catch (error) {

            hidePhone();

        } finally {

            loading = false;

        }
    }

    timer = setInterval(loadSms, 2000);

    loadSms();

    window.addEventListener("pagehide", function () {
        clearInterval(timer);
        hidePhone();
    });

});