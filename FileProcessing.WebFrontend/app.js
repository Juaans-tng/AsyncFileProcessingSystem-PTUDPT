(() => {
  const STORAGE_KEY_API_URL = 'async_file_api_base_url';
  const POLL_INTERVAL_MS = 2000;

  // Mặc định trỏ tới cổng 5001 của file-api trên cùng host
  const defaultApiUrl = `${window.location.protocol}//${window.location.hostname || 'localhost'}:5001`;
  let apiBaseUrl = normalizeUrl(localStorage.getItem(STORAGE_KEY_API_URL) || defaultApiUrl);

  let selectedFile = null;
  let highlightedJobId = null;
  let pollTimerId = null;
  let isFetchingJobs = false;

  // DOM Elements
  const apiBaseUrlInput = document.getElementById('apiBaseUrlInput');
  const saveApiUrlBtn = document.getElementById('saveApiUrlBtn');
  const apiStatusBadge = document.getElementById('apiStatusBadge');
  const apiStatusDot = document.getElementById('apiStatusDot');
  const apiStatusText = document.getElementById('apiStatusText');

  const statTotal = document.getElementById('statTotal');
  const statActive = document.getElementById('statActive');
  const statCompleted = document.getElementById('statCompleted');
  const statFailed = document.getElementById('statFailed');

  const uploadJobForm = document.getElementById('uploadJobForm');
  const dropZone = document.getElementById('dropZone');
  const fileInput = document.getElementById('fileInput');
  const emptyFilePrompt = document.getElementById('emptyFilePrompt');
  const selectedFileBox = document.getElementById('selectedFileBox');
  const selectedFileName = document.getElementById('selectedFileName');
  const selectedFileMeta = document.getElementById('selectedFileMeta');
  const clearFileBtn = document.getElementById('clearFileBtn');
  const submitBtn = document.getElementById('submitBtn');
  const submitSpinner = document.getElementById('submitSpinner');
  const submitBtnText = document.getElementById('submitBtnText');
  const submitAlert = document.getElementById('submitAlert');

  const autoPollToggle = document.getElementById('autoPollToggle');
  const refreshNowBtn = document.getElementById('refreshNowBtn');
  const lastRefreshTime = document.getElementById('lastRefreshTime');
  const pollErrorBanner = document.getElementById('pollErrorBanner');
  const jobsTableBody = document.getElementById('jobsTableBody');

  // Khởi tạo giá trị đầu vào API URL
  apiBaseUrlInput.value = apiBaseUrl;

  saveApiUrlBtn.addEventListener('click', () => {
    const candidate = normalizeUrl(apiBaseUrlInput.value);
    if (!candidate) {
      return;
    }
    apiBaseUrl = candidate;
    apiBaseUrlInput.value = apiBaseUrl;
    localStorage.setItem(STORAGE_KEY_API_URL, apiBaseUrl);
    fetchJobs();
  });

  apiBaseUrlInput.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') {
      e.preventDefault();
      saveApiUrlBtn.click();
    }
  });

  // Chọn tệp & Kéo thả tệp
  dropZone.addEventListener('click', (e) => {
    if (e.target.closest('#clearFileBtn')) {
      return;
    }
    fileInput.click();
  });

  fileInput.addEventListener('change', () => {
    if (fileInput.files && fileInput.files.length > 0) {
      setSelectedFile(fileInput.files[0]);
    }
  });

  dropZone.addEventListener('dragover', (e) => {
    e.preventDefault();
    dropZone.classList.add('border-slate-600', 'bg-slate-100');
  });

  dropZone.addEventListener('dragleave', () => {
    dropZone.classList.remove('border-slate-600', 'bg-slate-100');
  });

  dropZone.addEventListener('drop', (e) => {
    e.preventDefault();
    dropZone.classList.remove('border-slate-600', 'bg-slate-100');
    if (e.dataTransfer?.files && e.dataTransfer.files.length > 0) {
      setSelectedFile(e.dataTransfer.files[0]);
    }
  });

  clearFileBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    clearSelectedFile();
  });

  // Xử lý nút "Gửi & Bắt đầu xử lý": POST /files -> POST /jobs
  uploadJobForm.addEventListener('submit', async (e) => {
    e.preventDefault();

    if (!selectedFile) {
      showSubmitAlert('error', 'Vui lòng chọn một tệp từ máy tính trước khi gửi xử lý.');
      return;
    }

    const operationRadio = uploadJobForm.querySelector('input[name="operationType"]:checked');
    const operationType = operationRadio ? operationRadio.value : 'CompressZip';

    setSubmittingState(true, 'Đang tải tệp lên máy chủ (POST /files)...');
    showSubmitAlert('info', `Đang tải tệp "${selectedFile.name}" (${formatBytes(selectedFile.size)}) lên FileApi...`);

    try {
      // Bước 1: Upload tệp qua POST /files
      const formData = new FormData();
      formData.append('file', selectedFile);

      const uploadResponse = await fetch(`${apiBaseUrl}/files`, {
        method: 'POST',
        body: formData
      });

      if (!uploadResponse.ok) {
        const errMsg = await extractErrorMessage(uploadResponse);
        throw new Error(`Upload tệp thất bại (HTTP ${uploadResponse.status}): ${errMsg}`);
      }

      const uploadedFile = await uploadResponse.json();

      // Bước 2: Gọi ngay POST /jobs để đẩy yêu cầu xử lý vào RabbitMQ
      setSubmittingState(true, 'Đang tạo Job xử lý (POST /jobs)...');
      showSubmitAlert(
        'info',
        `Đã tải tệp thành công (FileId: ${uploadedFile.id}). Đang gửi yêu cầu ${formatOperationName(operationType)} vào RabbitMQ...`
      );

      const createJobResponse = await fetch(`${apiBaseUrl}/jobs`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json'
        },
        body: JSON.stringify({
          fileId: uploadedFile.id,
          operationType: operationType
        })
      });

      if (!createJobResponse.ok) {
        const errMsg = await extractErrorMessage(createJobResponse);
        throw new Error(`Tạo Job thất bại (HTTP ${createJobResponse.status}): ${errMsg}`);
      }

      const createdJob = await createJobResponse.json();
      highlightedJobId = createdJob.id;

      showSubmitAlert(
        'success',
        `Đã tải tệp và khởi tạo yêu cầu xử lý thành công!`,
        [
          `Tên tệp: ${uploadedFile.fileName} (${formatBytes(uploadedFile.sizeBytes)})`,
          `Mã FileId: ${uploadedFile.id}`,
          `Mã JobId: ${createdJob.id}`,
          `Trạng thái ban đầu: ${createdJob.status} — đã đẩy vào hàng đợi RabbitMQ`
        ]
      );

      clearSelectedFile();
      await fetchJobs();
    } catch (error) {
      showSubmitAlert('error', error.message || 'Không thể kết nối tới FileApi. Vui lòng kiểm tra container file-api.');
    } finally {
      setSubmittingState(false, 'Gửi & Bắt đầu xử lý');
    }
  });

  // Điều khiển Auto-polling
  autoPollToggle.addEventListener('change', () => {
    if (autoPollToggle.checked) {
      startPolling();
      fetchJobs();
    } else {
      stopPolling();
    }
  });

  refreshNowBtn.addEventListener('click', () => {
    fetchJobs();
  });

  function setSelectedFile(file) {
    selectedFile = file;
    selectedFileName.textContent = file.name;
    selectedFileMeta.textContent = `${formatBytes(file.size)} • ${file.type || 'application/octet-stream'}`;
    emptyFilePrompt.classList.add('hidden');
    selectedFileBox.classList.remove('hidden');
  }

  function clearSelectedFile() {
    selectedFile = null;
    fileInput.value = '';
    emptyFilePrompt.classList.remove('hidden');
    selectedFileBox.classList.add('hidden');
  }

  function setSubmittingState(isSubmitting, labelText) {
    submitBtn.disabled = isSubmitting;
    submitBtnText.textContent = labelText;
    submitSpinner.classList.toggle('hidden', !isSubmitting);
  }

  function showSubmitAlert(type, title, details = []) {
    const styles = {
      success: 'bg-emerald-50 border-emerald-200 text-emerald-800',
      error: 'bg-rose-50 border-rose-200 text-rose-800',
      info: 'bg-blue-50 border-blue-200 text-blue-800'
    };

    submitAlert.className = `rounded-lg border p-3.5 text-xs space-y-1.5 ${styles[type] || styles.info}`;
    const detailHtml = details.length > 0
      ? `<ul class="list-disc list-inside space-y-0.5 font-mono text-[11px] opacity-90">${details.map((d) => `<li>${escapeHtml(d)}</li>`).join('')}</ul>`
      : '';

    submitAlert.innerHTML = `<p class="font-semibold">${escapeHtml(title)}</p>${detailHtml}`;
    submitAlert.classList.remove('hidden');
  }

  async function fetchJobs() {
    if (isFetchingJobs) {
      return;
    }

    isFetchingJobs = true;
    try {
      const response = await fetch(`${apiBaseUrl}/jobs`, {
        method: 'GET',
        headers: { 'Accept': 'application/json' },
        cache: 'no-store'
      });

      if (!response.ok) {
        throw new Error(`HTTP ${response.status} (${response.statusText})`);
      }

      const jobs = await response.json();
      setApiOnlineState(true);
      pollErrorBanner.classList.add('hidden');
      lastRefreshTime.textContent = new Date().toLocaleTimeString('vi-VN');

      updateStats(jobs);
      renderJobsTable(jobs);
    } catch (err) {
      setApiOnlineState(false);
      pollErrorBanner.textContent = `Không thể kết nối tới GET ${apiBaseUrl}/jobs (${err.message}). Hãy đảm bảo container file-api đang chạy ở cổng 5001.`;
      pollErrorBanner.classList.remove('hidden');
    } finally {
      isFetchingJobs = false;
    }
  }

  function updateStats(jobs) {
    const total = jobs.length;
    let active = 0;
    let completed = 0;
    let failed = 0;

    for (const job of jobs) {
      const status = String(job.status);
      if (status === 'Pending' || status === 'Processing' || status === '0' || status === '1') {
        active++;
      } else if (status === 'Completed' || status === '2') {
        completed++;
      } else if (status === 'Failed' || status === '3') {
        failed++;
      }
    }

    statTotal.textContent = String(total);
    statActive.textContent = String(active);
    statCompleted.textContent = String(completed);
    statFailed.textContent = String(failed);
  }

  function renderJobsTable(jobs) {
    if (!Array.isArray(jobs) || jobs.length === 0) {
      jobsTableBody.innerHTML = `
        <tr>
          <td colspan="5" class="px-4 py-12 text-center">
            <p class="text-sm font-medium text-slate-700">Chưa có Job xử lý nào trong hệ thống</p>
            <p class="text-xs text-slate-500 mt-1">Hãy chọn tệp ở cột bên trái và nhấn "Gửi &amp; Bắt đầu xử lý" để bắt đầu.</p>
          </td>
        </tr>`;
      return;
    }

    jobsTableBody.innerHTML = jobs.map((job) => {
      const statusKey = normalizeStatus(job.status);
      const opKey = normalizeOperation(job.operationType);
      const fileName = job.file?.fileName || '(Không rõ tên tệp)';
      const fileSize = typeof job.file?.sizeBytes === 'number' ? formatBytes(job.file.sizeBytes) : '';
      const isHighlighted = highlightedJobId && job.id === highlightedJobId;
      const rowBg = isHighlighted ? 'bg-slate-50/90' : 'hover:bg-slate-50/60';
      const downloadUrl = `${apiBaseUrl}/files/${encodeURIComponent(job.fileId)}/result`;

      return `
        <tr class="${rowBg} transition">
          <td class="px-4 py-3.5 align-top">
            <div class="font-medium text-slate-900 break-all">${escapeHtml(fileName)}</div>
            <div class="text-xs text-slate-500 mt-0.5">
              ${fileSize ? `<span>${escapeHtml(fileSize)}</span> &bull; ` : ''}
              <span class="font-mono" title="JobId: ${escapeHtml(job.id)}">Job: ${escapeHtml(shortGuid(job.id))}</span>
            </div>
          </td>
          <td class="px-4 py-3.5 align-top whitespace-nowrap">
            <span class="inline-flex items-center px-2.5 py-1 rounded-lg text-xs font-medium bg-slate-100 text-slate-700 border border-slate-200">
              ${escapeHtml(formatOperationName(opKey))}
            </span>
          </td>
          <td class="px-4 py-3.5 align-top whitespace-nowrap">
            ${renderStatusBadge(statusKey)}
          </td>
          <td class="px-4 py-3.5 align-top max-w-xs">
            <div class="text-xs text-slate-500">
              Tạo: <span class="text-slate-700 font-medium">${escapeHtml(formatDateTime(job.createdAt))}</span>
            </div>
            <div class="text-xs text-slate-600 mt-1 break-words">
              ${escapeHtml(job.resultMessage || '—')}
            </div>
          </td>
          <td class="px-4 py-3.5 align-top text-right whitespace-nowrap">
            ${statusKey === 'Completed'
              ? `<a
                   href="${escapeHtml(downloadUrl)}"
                   class="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-slate-900 hover:bg-slate-800 text-white text-xs font-medium transition shadow-sm"
                   title="Tải tệp kết quả từ GET /files/${escapeHtml(job.fileId)}/result"
                 >
                   <svg class="w-3.5 h-3.5" fill="none" viewBox="0 0 24 24" stroke="currentColor" stroke-width="2">
                     <path stroke-linecap="round" stroke-linejoin="round" d="M3 16.5v2.25A2.25 2.25 0 0 0 5.25 21h13.5A2.25 2.25 0 0 0 21 18.75V16.5M16.5 12 12 16.5m0 0L7.5 12m4.5 4.5V3" />
                   </svg>
                   Tải kết quả
                 </a>`
              : `<span class="text-xs text-slate-400">${statusKey === 'Failed' ? 'Không có tệp' : 'Đang chờ...'}</span>`
            }
          </td>
        </tr>`;
    }).join('');
  }

  function renderStatusBadge(status) {
    switch (status) {
      case 'Pending':
        return `
          <span class="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg text-xs font-medium bg-amber-50 text-amber-800 border border-amber-200">
            <span class="w-1.5 h-1.5 rounded-full bg-amber-500"></span>
            Pending
          </span>`;
      case 'Processing':
        return `
          <span class="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg text-xs font-medium bg-blue-50 text-blue-800 border border-blue-200">
            <span class="w-1.5 h-1.5 rounded-full bg-blue-600 animate-ping"></span>
            Processing
          </span>`;
      case 'Completed':
        return `
          <span class="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg text-xs font-medium bg-emerald-50 text-emerald-800 border border-emerald-200">
            <span class="w-1.5 h-1.5 rounded-full bg-emerald-600"></span>
            Completed
          </span>`;
      case 'Failed':
        return `
          <span class="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg text-xs font-medium bg-rose-50 text-rose-800 border border-rose-200">
            <span class="w-1.5 h-1.5 rounded-full bg-rose-600"></span>
            Failed
          </span>`;
      default:
        return `
          <span class="inline-flex items-center px-2.5 py-1 rounded-lg text-xs font-medium bg-slate-100 text-slate-700 border border-slate-200">
            ${escapeHtml(status)}
          </span>`;
    }
  }

  function setApiOnlineState(isOnline) {
    if (isOnline) {
      apiStatusBadge.className = 'inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg text-xs font-medium bg-emerald-50 text-emerald-700 border border-emerald-200';
      apiStatusDot.className = 'w-2 h-2 rounded-full bg-emerald-500';
      apiStatusText.textContent = 'FileApi trực tuyến';
    } else {
      apiStatusBadge.className = 'inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg text-xs font-medium bg-rose-50 text-rose-700 border border-rose-200';
      apiStatusDot.className = 'w-2 h-2 rounded-full bg-rose-500';
      apiStatusText.textContent = 'Mất kết nối FileApi';
    }
  }

  function startPolling() {
    stopPolling();
    pollTimerId = window.setInterval(() => {
      if (autoPollToggle.checked) {
        fetchJobs();
      }
    }, POLL_INTERVAL_MS);
  }

  function stopPolling() {
    if (pollTimerId !== null) {
      window.clearInterval(pollTimerId);
      pollTimerId = null;
    }
  }

  function normalizeStatus(rawStatus) {
    const map = { '0': 'Pending', '1': 'Processing', '2': 'Completed', '3': 'Failed' };
    const s = String(rawStatus ?? '');
    return map[s] || s;
  }

  function normalizeOperation(rawOp) {
    const map = { '0': 'CompressZip', '1': 'CreateThumbnail' };
    const s = String(rawOp ?? '');
    return map[s] || s;
  }

  function formatOperationName(op) {
    if (op === 'CompressZip') return 'Nén tệp (.ZIP)';
    if (op === 'CreateThumbnail') return 'Thumbnail 200x200';
    return op;
  }

  function formatBytes(bytes) {
    if (!Number.isFinite(bytes) || bytes < 0) return '0 B';
    if (bytes < 1024) return `${bytes} B`;
    const kb = bytes / 1024;
    if (kb < 1024) return `${kb.toFixed(1)} KB`;
    const mb = kb / 1024;
    return `${mb.toFixed(2)} MB`;
  }

  function formatDateTime(isoStr) {
    if (!isoStr) return '--';
    const d = new Date(isoStr);
    if (Number.isNaN(d.getTime())) return isoStr;
    return d.toLocaleString('vi-VN', {
      hour12: false,
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit',
      day: '2-digit',
      month: '2-digit',
      year: 'numeric'
    });
  }

  function shortGuid(guid) {
    const s = String(guid || '');
    return s.length > 13 ? `${s.slice(0, 8)}...` : s;
  }

  async function extractErrorMessage(response) {
    try {
      const text = await response.text();
      if (!text) return response.statusText;
      const parsed = JSON.parse(text);
      return parsed.message || parsed.detail || parsed.title || text;
    } catch {
      return response.statusText || 'Lỗi không xác định';
    }
  }

  function normalizeUrl(url) {
    return String(url || '').trim().replace(/\/+$/, '');
  }

  function escapeHtml(str) {
    return String(str ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  // Khởi động lần tải đầu tiên và vòng lặp auto-polling 2s
  fetchJobs();
  startPolling();
})();
