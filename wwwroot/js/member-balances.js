document.addEventListener("DOMContentLoaded", () => {
  const containers = [...document.querySelectorAll("[data-fifo-preview-container]")];
  containers.forEach(container => {
    const amountInput = container.querySelector("[data-fifo-amount-input]");
    const currencyInput = container.querySelector("[data-fifo-currency-input]");
    const previewBody = container.querySelector("[data-fifo-preview-body]");
    const aiDiffAlert = container.querySelector("[data-fifo-ai-diff-alert]");
    const overpaymentBox = container.querySelector("[data-fifo-overpayment-box]");
    const overpaymentDetail = container.querySelector("[data-fifo-overpayment-detail]");
    const capCheckbox = container.querySelector("[data-fifo-cap-checkbox]");
    const useCapButton = container.querySelector("[data-fifo-use-cap]");
    const tokenInput = container.querySelector('input[name="__RequestVerificationToken"]');
    if (!amountInput || !previewBody || !container.dataset.previewUrl) return;

    let timer = null;
    let activeAbort = null;
    let requestCounter = 0;

    const makeEl = (tag, text, className) => {
      const el = document.createElement(tag);
      if (className) el.className = className;
      if (text !== undefined && text !== null) el.textContent = String(text);
      return el;
    };

    const showEmpty = message => {
      previewBody.replaceChildren(makeEl("div", message, "fifo-preview-empty"));
      if (overpaymentBox) overpaymentBox.hidden = true;
      if (capCheckbox) capCheckbox.checked = false;
      if (aiDiffAlert) aiDiffAlert.hidden = true;
    };

    const renderPlan = data => {
      if (aiDiffAlert) aiDiffAlert.hidden = !data.amountDiffersFromAi;
      if (!data.succeeded) {
        showEmpty(data.errorMessage || container.dataset.previewErrorText || "Enter a valid amount.");
        if (aiDiffAlert) aiDiffAlert.hidden = !data.amountDiffersFromAi;
        return;
      }

      if (overpaymentBox) {
        overpaymentBox.hidden = !data.isOverpayment;
        if (!data.isOverpayment && capCheckbox) capCheckbox.checked = false;
      }
      if (overpaymentDetail && data.isOverpayment) {
        overpaymentDetail.textContent = `(${data.totalOutstandingBeforeText} / +${data.excessAmountText})`;
      }
      if (useCapButton && data.cappedAmountInvariant) {
        useCapButton.dataset.capValue = data.cappedAmountInvariant;
      }

      const summary = makeEl("div", null, "fifo-preview-summary");
      const summaryLeft = makeEl("span", container.dataset.totalAllocatedLabel || "Total allocated");
      const summaryRight = document.createElement("span");
      summaryRight.append(
        makeEl("strong", data.totalAllocatedText),
        document.createTextNode(` · ${container.dataset.remainingOutstandingLabel || "Remaining"}: `),
        makeEl("strong", data.remainingOutstandingAfterText)
      );
      summary.append(summaryLeft, summaryRight);

      const tableWrap = makeEl("div", null, "table-responsive");
      const table = makeEl("table", null, "app-table fifo-preview-table");
      const thead = document.createElement("thead");
      const headRow = document.createElement("tr");
      [
        "#",
        container.dataset.billLabel || "Bill",
        container.dataset.dateLabel || "Date",
        container.dataset.remainingBeforeLabel || "Remaining",
        container.dataset.allocatedLabel || "Allocated",
        container.dataset.remainingAfterLabel || "After",
        container.dataset.statusLabel || "Status"
      ].forEach(label => headRow.appendChild(makeEl("th", label)));
      thead.appendChild(headRow);
      table.appendChild(thead);

      const tbody = document.createElement("tbody");
      (data.items || []).forEach(item => {
        const tr = makeEl("tr", null, item.isAffected ? "fifo-row-affected" : "fifo-row-untouched");
        tr.appendChild(makeEl("td", item.order));

        const billTd = document.createElement("td");
        billTd.append(makeEl("strong", item.merchantName), makeEl("small", item.transactionNumber));
        tr.appendChild(billTd);

        tr.appendChild(makeEl("td", item.effectiveDateText));
        tr.appendChild(makeEl("td", item.remainingBeforeText));

        const allocTd = document.createElement("td");
        allocTd.appendChild(makeEl("strong", item.allocatedAmountText));
        tr.appendChild(allocTd);

        tr.appendChild(makeEl("td", item.remainingAfterText));

        const statusTd = document.createElement("td");
        statusTd.appendChild(makeEl("span", item.statusAfterLabel, `status ${item.statusAfterCss}`));
        tr.appendChild(statusTd);
        tbody.appendChild(tr);
      });
      table.appendChild(tbody);
      tableWrap.appendChild(table);
      previewBody.replaceChildren(summary, tableWrap);
    };

    const triggerPreview = () => {
      clearTimeout(timer);
      const rawValue = (amountInput.value || "").trim();
      if (!rawValue) {
        showEmpty(container.dataset.enterValidAmountText || "Enter an amount to preview FIFO allocation.");
        return;
      }

      timer = setTimeout(async () => {
        activeAbort?.abort();
        const controller = new AbortController();
        activeAbort = controller;
        const seq = ++requestCounter;

        const formData = new FormData();
        if (tokenInput) formData.set("__RequestVerificationToken", tokenInput.value);
        formData.set("MemberUserId", container.dataset.memberId || "");
        formData.set("Amount", rawValue);
        const currency = currencyInput ? currencyInput.value : (container.dataset.currencyCode || "IDR");
        formData.set("CurrencyCode", currency);
        if (container.dataset.requestId) formData.set("RequestId", container.dataset.requestId);

        try {
          const response = await fetch(container.dataset.previewUrl, {
            method: "POST",
            body: formData,
            credentials: "same-origin",
            redirect: "error",
            signal: controller.signal
          });
          if (!response.ok) throw new Error("preview-failed");
          const data = await response.json();
          if (seq !== requestCounter) return;
          renderPlan(data);
        } catch (err) {
          if (err?.name === "AbortError") return;
          if (seq === requestCounter) {
            showEmpty(container.dataset.previewErrorText || "Unable to preview FIFO allocation.");
          }
        }
      }, 220);
    };

    amountInput.addEventListener("input", triggerPreview);
    currencyInput?.addEventListener("change", triggerPreview);
    useCapButton?.addEventListener("click", () => {
      if (!useCapButton.dataset.capValue) return;
      amountInput.value = useCapButton.dataset.capValue;
      triggerPreview();
    });
  });

  document.querySelectorAll("[data-consolidated-upload-form]").forEach(form => {
    form.addEventListener("submit", event => {
      const fileInput = form.querySelector('input[type="file"]');
      if (fileInput && !fileInput.files?.length) return;
      if (event.submitter) event.submitter.disabled = true;
    });
  });
});
