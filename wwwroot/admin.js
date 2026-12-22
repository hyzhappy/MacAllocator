const reveal = document.getElementById("reveal");
reveal?.addEventListener("click", () => {
    const input = document.getElementById("adminKey");
    const showing = input.type === "password";
    input.type = showing ? "text" : "password";
    reveal.setAttribute("aria-pressed", String(showing));
    reveal.setAttribute("aria-label", showing ? "隐藏密钥" : "显示密钥");
});
