(() => {
    "use strict";

    const form = document.querySelector("#reset-form");
    const passwordInput = document.querySelector("#password");
    const confirmInput = document.querySelector("#confirm-password");
    const submitButton = document.querySelector("#submit-button");
    const retryButton = document.querySelector("#retry-button");
    const statusButton = document.querySelector("#status-button");
    const status = document.querySelector("#status");
    const policyLoading = document.querySelector("#policy-loading");
    const policyRules = document.querySelector("#policy-rules");
    const violations = document.querySelector("#violations");

    const fragment = new URLSearchParams(window.location.hash.slice(1));
    const token = fragment.get("token");
    window.history.replaceState(null, "", window.location.pathname);

    let apiBaseUrl;
    let activeOperationId;
    let activePassword;

    const errorMessages = {
        invalid_token: "This reset link is invalid. Request a new link through the recovery process.",
        unauthenticated: "This reset link is invalid. Request a new link through the recovery process.",
        link_expired: "This reset link has expired. Request a new link through the recovery process.",
        recovery_expired: "This reset link has expired. Request a new link through the recovery process.",
        token_used: "This reset link has already been used. Check the reset status or request assistance.",
        policy_violation: "The password does not meet the current requirements.",
        throttled: "Too many requests. Wait briefly before trying again.",
        dependency_unavailable: "The reset service is temporarily unavailable. Your reset status may be unknown.",
        not_found: "The reset status could not be confirmed. This does not prove that the request failed."
    };

    function setStatus(message) {
        status.textContent = message;
    }

    function clearViolations() {
        violations.replaceChildren();
    }

    function showViolations(items) {
        clearViolations();
        if (!Array.isArray(items)) {
            return;
        }

        for (const item of items) {
            if (item && typeof item.description === "string") {
                const entry = document.createElement("li");
                entry.textContent = item.description;
                violations.append(entry);
            }
        }
    }

    function safeError(payload) {
        const code = payload && payload.error && payload.error.code;
        return typeof code === "string" && errorMessages[code]
            ? errorMessages[code]
            : "The reset service could not complete the request. Your reset status may be unknown.";
    }

    async function readJson(response) {
        try {
            return await response.json();
        } catch {
            return null;
        }
    }

    async function apiRequest(path, options = {}) {
        const headers = new Headers();
        if (options.body !== undefined) {
            headers.set("Content-Type", "application/json");
        }
        if (options.resetToken) {
            headers.set("Authorization", `ResetToken ${token}`);
        }

        const response = await fetch(new URL(path, apiBaseUrl), {
            method: options.method || "GET",
            headers,
            body: options.body === undefined ? undefined : JSON.stringify(options.body),
            mode: "cors",
            credentials: "omit",
            cache: "no-store",
            redirect: "error",
            referrerPolicy: "no-referrer"
        });
        return { response, payload: await readJson(response) };
    }

    function renderPolicy(policy) {
        if (!policy || !Array.isArray(policy.rules)) {
            throw new Error("invalid_policy");
        }

        policyRules.replaceChildren();
        for (const rule of policy.rules) {
            if (rule && typeof rule.description === "string") {
                const item = document.createElement("li");
                item.textContent = rule.description;
                policyRules.append(item);
            }
        }
        policyLoading.hidden = true;
    }

    function setBusy(busy) {
        submitButton.disabled = busy;
        retryButton.disabled = busy;
        statusButton.disabled = busy;
    }

    function finishWithFailure(message) {
        activePassword = undefined;
        passwordInput.value = "";
        confirmInput.value = "";
        form.hidden = true;
        retryButton.hidden = true;
        statusButton.hidden = true;
        setBusy(false);
        setStatus(message);
    }

    function finishWithSuccess() {
        finishWithFailure("Your password reset is complete.");
    }

    function showUnknownState(message) {
        form.hidden = true;
        retryButton.hidden = !activeOperationId || activePassword === undefined;
        statusButton.hidden = !activeOperationId;
        setBusy(false);
        setStatus(message);
    }

    function handleOperation(payload) {
        if (!payload ||
            payload.operation_id !== activeOperationId ||
            typeof payload.status !== "string") {
            showUnknownState("The service returned an unreadable status. Check the reset status before trying again.");
            return;
        }

        if (payload.status === "succeeded") {
            if (typeof payload.reset_receipt !== "string" ||
                payload.reset_receipt.length === 0 ||
                !["unlocked", "not_required"].includes(payload.unlock_status)) {
                showUnknownState("The service has not confirmed all reset requirements. Check the reset status again.");
                return;
            }
            finishWithSuccess();
            return;
        }

        if (payload.status === "pending") {
            showUnknownState("Your reset is still processing. Check the status again shortly.");
            return;
        }

        if (payload.status === "failed") {
            finishWithFailure("The reset was not completed. Request assistance through the recovery process.");
            return;
        }

        showUnknownState("The reset result is not yet known. Check the status before taking another action.");
    }

    async function loadPolicy() {
        const result = await apiRequest("v1/policy");
        if (!result.response.ok) {
            throw new Error("policy_unavailable");
        }
        renderPolicy(result.payload);
    }

    async function checkStatus() {
        if (!activeOperationId) {
            return;
        }

        setBusy(true);
        setStatus("Checking the issuer's reset status…");
        try {
            const result = await apiRequest(
                `v1/reset-operations/${encodeURIComponent(activeOperationId)}`,
                { resetToken: true });
            if (!result.response.ok) {
                showUnknownState(safeError(result.payload));
                return;
            }
            handleOperation(result.payload);
        } catch {
            showUnknownState("The reset status could not be reached. This does not prove the reset failed.");
        }
    }

    async function sendReset() {
        if (!activeOperationId || activePassword === undefined) {
            return;
        }

        setBusy(true);
        retryButton.hidden = true;
        statusButton.hidden = true;
        setStatus("Submitting your reset securely…");
        try {
            const result = await apiRequest("v1/resets", {
                method: "POST",
                body: {
                    token,
                    new_password: activePassword,
                    operation_id: activeOperationId
                }
            });

            if (result.response.status === 422) {
                showViolations(result.payload && result.payload.violations);
                activeOperationId = undefined;
                activePassword = undefined;
                form.hidden = false;
                setBusy(false);
                setStatus(safeError(result.payload));
                return;
            }

            if (result.response.status !== 200 && result.response.status !== 202) {
                showUnknownState(safeError(result.payload));
                return;
            }

            handleOperation(result.payload);
        } catch {
            showUnknownState("The response was interrupted. Retry the same request or check its status; do not create a new request.");
        }
    }

    form.addEventListener("submit", async event => {
        event.preventDefault();
        clearViolations();
        if (!token || !apiBaseUrl || !form.reportValidity()) {
            return;
        }
        if (passwordInput.value !== confirmInput.value) {
            setStatus("The password entries do not match.");
            confirmInput.focus();
            return;
        }

        setBusy(true);
        setStatus("Checking the password against the current issuer policy…");
        try {
            const result = await apiRequest("v1/password/validate", {
                method: "POST",
                body: { token, password: passwordInput.value }
            });
            if (!result.response.ok) {
                showViolations(result.payload && result.payload.violations);
                setBusy(false);
                setStatus(safeError(result.payload));
                return;
            }
            if (result.payload?.valid !== true ||
                !Array.isArray(result.payload.violations) ||
                result.payload.violations.length !== 0) {
                showViolations(result.payload && result.payload.violations);
                setBusy(false);
                setStatus("Choose a password that meets the current requirements.");
                return;
            }

            activeOperationId = window.crypto.randomUUID();
            activePassword = passwordInput.value;
            passwordInput.value = "";
            confirmInput.value = "";
            await sendReset();
        } catch {
            setBusy(false);
            setStatus("The password could not be validated. No reset was submitted.");
        }
    });

    retryButton.addEventListener("click", sendReset);
    statusButton.addEventListener("click", checkStatus);

    async function initialize() {
        if (!token) {
            form.hidden = true;
            setStatus("This page was opened without a reset token. Use the private link sent to your registered inbox.");
        }

        try {
            const configResponse = await fetch("/api/reset/config", {
                cache: "no-store",
                credentials: "same-origin",
                referrerPolicy: "no-referrer"
            });
            const config = await readJson(configResponse);
            if (!configResponse.ok ||
                typeof config?.apiBaseUrl !== "string" ||
                !config.apiBaseUrl.startsWith("https://")) {
                throw new Error("reset_api_unavailable");
            }
            const parsedBaseUrl = new URL(config.apiBaseUrl);
            if (parsedBaseUrl.username || parsedBaseUrl.password || parsedBaseUrl.search || parsedBaseUrl.hash) {
                throw new Error("invalid_reset_api_url");
            }
            apiBaseUrl = parsedBaseUrl.href.endsWith("/") ? parsedBaseUrl.href : `${parsedBaseUrl.href}/`;
            await loadPolicy();
            if (token) {
                form.hidden = false;
                setStatus("Your link is ready. Set a new password to continue.");
            }
        } catch {
            policyLoading.textContent = "Current password requirements are unavailable.";
            if (token) {
                setStatus("The reset service is unavailable. Try again later.");
            }
        }
    }

    initialize();
})();
