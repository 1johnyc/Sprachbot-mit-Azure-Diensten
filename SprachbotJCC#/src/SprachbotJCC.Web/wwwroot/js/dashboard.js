(() => {
  const loginForm = document.getElementById("login-form");
  const loginMessage = document.getElementById("login-message");
  const loginZone = document.getElementById("zone-connexion");
  const dashboardZone = document.getElementById("zone-tableau");

  const tbody = document.getElementById("users-tbody");
  const searchInput = document.getElementById("search-input");
  const refreshButton = document.getElementById("refresh-button");
  const addButton = document.getElementById("add-button");
  const prevPageButton = document.getElementById("prev-page");
  const nextPageButton = document.getElementById("next-page");
  const pageIndicator = document.getElementById("page-indicator");

  const exportJson = document.getElementById("export-json");
  const exportCsv = document.getElementById("export-csv");
  const exportPdf = document.getElementById("export-pdf");
  const logoutButton = document.getElementById("logout-button");

  const statTotal = document.getElementById("stat-total");
  const statToday = document.getElementById("stat-today");
  const statWeek = document.getElementById("stat-week");

  const userDialog = document.getElementById("user-dialog");
  const userForm = document.getElementById("user-form");
  const userDialogTitle = document.getElementById("user-dialog-title");
  const cancelUserDialog = document.getElementById("cancel-user-dialog");

  if (!loginForm || !dashboardZone || !tbody || !userDialog || !userForm) {
    return;
  }

  const state = {
    pageSize: 25,
    offset: 0,
    total: 0,
    search: "",
    editUserId: null
  };

  class ApiError extends Error {
    constructor(message, status) {
      super(message);
      this.status = status;
    }
  }

  async function request(path, init = {}) {
    const headers = new Headers(init.headers || {});
    if (!headers.has("Content-Type") && init.body) {
      headers.set("Content-Type", "application/json");
    }

    const response = await fetch(path, {
      ...init,
      headers,
      credentials: "include"
    });

    const payload = await response.json().catch(() => ({}));
    if (!response.ok) {
      throw new ApiError(payload.error || "Anfrage fehlgeschlagen.", response.status);
    }

    return payload;
  }

  function setLoginMessage(message, isError = false) {
    loginMessage.textContent = message;
    loginMessage.classList.toggle("text-danger", isError);
  }

  function updateExports() {
    const query = state.search ? `?search=${encodeURIComponent(state.search)}` : "";
    exportJson.href = `/api/users/export/json${query}`;
    exportCsv.href = `/api/users/export/csv${query}`;
    exportPdf.href = `/api/users/export/pdf${query}`;
  }

  function renderPagination() {
    const page = Math.floor(state.offset / state.pageSize) + 1;
    const maxPage = Math.max(1, Math.ceil(state.total / state.pageSize));
    pageIndicator.textContent = `Seite ${page} / ${maxPage}`;
    prevPageButton.disabled = state.offset <= 0;
    nextPageButton.disabled = state.offset + state.pageSize >= state.total;
  }

  function readFormData() {
    const data = new FormData(userForm);
    return {
      firstName: (data.get("firstName") || "").toString().trim(),
      lastName: (data.get("lastName") || "").toString().trim(),
      email: (data.get("email") || "").toString().trim(),
      birthDate: (data.get("birthDate") || "").toString().trim() || null,
      phoneNumber: (data.get("phone") || "").toString().trim() || null,
      streetAddress: (data.get("street") || "").toString().trim() || null,
      zipCode: (data.get("zip") || "").toString().trim() || null,
      city: (data.get("city") || "").toString().trim() || null,
      country: (data.get("country") || "").toString().trim() || null
    };
  }

  function fillUserForm(user) {
    userForm.elements.userId.value = user?.userId || "";
    userForm.elements.firstName.value = user?.firstName || "";
    userForm.elements.lastName.value = user?.lastName || "";
    userForm.elements.email.value = user?.email || "";
    userForm.elements.birthDate.value = user?.birthDate || "";
    userForm.elements.phone.value = user?.phoneNumber || "";
    userForm.elements.street.value = user?.streetAddress || "";
    userForm.elements.zip.value = user?.zipCode || "";
    userForm.elements.city.value = user?.city || "";
    userForm.elements.country.value = user?.country || "";
  }

  function openUserDialog(user) {
    state.editUserId = user?.userId || null;
    userDialogTitle.textContent = state.editUserId ? "Benutzer bearbeiten" : "Benutzer hinzufuegen";
    fillUserForm(user || null);
    userDialog.showModal();
  }

  function closeUserDialog() {
    userDialog.close();
  }

  async function loadStats() {
    const stats = await request("/api/users/stats");
    statTotal.textContent = stats.total || 0;
    statToday.textContent = stats.registeredToday || 0;
    statWeek.textContent = stats.registeredThisWeek || 0;
  }

  async function loadUsers() {
    const query = new URLSearchParams();
    query.set("limit", String(state.pageSize));
    query.set("offset", String(state.offset));
    if (state.search) {
      query.set("search", state.search);
    }

    const data = await request(`/api/users?${query.toString()}`);
    state.total = data.total || 0;
    tbody.innerHTML = "";

    (data.users || []).forEach((user) => {
      const tr = document.createElement("tr");
      tr.innerHTML = `
        <td>${user.userId ?? ""}</td>
        <td>${user.firstName ?? ""}</td>
        <td>${user.lastName ?? ""}</td>
        <td>${user.email ?? ""}</td>
        <td>${user.country ?? ""}</td>
        <td>
          <button type="button" data-action="edit" data-id="${user.userId}">Bearbeiten</button>
          <button type="button" data-action="delete" data-id="${user.userId}">Löschen</button>
        </td>
      `;

      tr.querySelector("[data-action='edit']")?.addEventListener("click", async () => {
        const full = await request(`/api/users/${user.userId}`);
        openUserDialog(full);
      });

      tr.querySelector("[data-action='delete']")?.addEventListener("click", async () => {
        if (!confirm("Diesen Benutzer wirklich löschen?")) {
          return;
        }

        await request(`/api/users/${user.userId}`, { method: "DELETE" });
        await Promise.all([loadUsers(), loadStats()]);
      });

      tbody.appendChild(tr);
    });

    renderPagination();
    updateExports();
  }

  async function loadDashboardData() {
    await Promise.all([loadUsers(), loadStats()]);
  }

  async function ensureSession() {
    const session = await request("/api/dashboard/session");
    if (!session.databaseConfigured) {
      setLoginMessage("Der Datenbankserver ist auf dem Server nicht konfiguriert.", true);
      return;
    }

    if (!session.authenticated) {
      loginZone.hidden = false;
      dashboardZone.hidden = true;
      return;
    }

    loginZone.hidden = true;
    dashboardZone.hidden = false;
    await loadDashboardData();
  }

  loginForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    const formData = new FormData(loginForm);
    const username = (formData.get("username") || "").toString().trim();
    const password = (formData.get("password") || "").toString();

    try {
      await request("/api/dashboard/login", {
        method: "POST",
        body: JSON.stringify({ username, password })
      });

      setLoginMessage("Verbunden.");
      loginZone.hidden = true;
      dashboardZone.hidden = false;
      state.offset = 0;
      await loadDashboardData();
    } catch (error) {
      setLoginMessage(error.message || "Anmeldung fehlgeschlagen.", true);
    }
  });

  refreshButton.addEventListener("click", async () => {
    await loadDashboardData();
  });

  addButton.addEventListener("click", () => openUserDialog(null));

  searchInput.addEventListener("input", async () => {
    state.search = searchInput.value.trim();
    state.offset = 0;
    await loadUsers();
  });

  prevPageButton.addEventListener("click", async () => {
    state.offset = Math.max(0, state.offset - state.pageSize);
    await loadUsers();
  });

  nextPageButton.addEventListener("click", async () => {
    state.offset += state.pageSize;
    await loadUsers();
  });

  userForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    const payload = readFormData();

    if (state.editUserId) {
      await request(`/api/users/${state.editUserId}`, {
        method: "PUT",
        body: JSON.stringify(payload)
      });
    } else {
      await request("/api/users", {
        method: "POST",
        body: JSON.stringify(payload)
      });
    }

    closeUserDialog();
    await Promise.all([loadUsers(), loadStats()]);
  });

  cancelUserDialog.addEventListener("click", () => {
    closeUserDialog();
  });

  logoutButton.addEventListener("click", async () => {
    await request("/api/dashboard/logout", { method: "POST" });
    loginZone.hidden = false;
    dashboardZone.hidden = true;
    setLoginMessage("Abgemeldet.");
  });

  ensureSession().catch((error) => {
    setLoginMessage(error.message || "Dashboard konnte nicht initialisiert werden.", true);
  });
})();
