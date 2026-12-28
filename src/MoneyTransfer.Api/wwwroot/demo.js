// Demo page for the API. Only served in Development. It uses the same public endpoints as any other client.
const $ = id => document.getElementById(id);
const lira = value => new Intl.NumberFormat("tr-TR", { style: "currency", currency: "TRY" }).format(value);
const types = { Transfer: "Transfer", Deposit: "Para yatırma", Reversal: "İade" };
const reasons = {
  insufficient_funds: "Ayşe'nin bakiyesi yetmiyor. Para yerinde duruyor.",
  per_transfer_limit_exceeded: "Tek seferde en fazla 50.000 TL gönderilebilir.",
  daily_limit_exceeded: "Günlük gönderim limiti doldu.",
};
let bank;

async function call(token, method, path, body, key) {
  const response = await fetch(path, {
    method,
    headers: {
      "Content-Type": "application/json",
      ...(token && { Authorization: `Bearer ${token}` }),
      ...(key && { "Idempotency-Key": key }),
    },
    body: body && JSON.stringify(body),
  });
  const data = await response.json().catch(() => ({}));
  if (!response.ok && response.status !== 422) {
    throw new Error(response.status === 429 ? "Çok hızlı denedin, bir dakika bekle." : "Sunucu cevap veremedi, tekrar dene.");
  }
  return { ok: response.ok, data };
}

const token = async (userId, role) => (await call(null, "POST", "dev/token", { userId, role })).data.accessToken;
const newKey = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, "0")).join("");

async function open(name) {
  const access = await token(`${name}-${newKey()}`, "customer");
  const { data } = await call(access, "POST", "api/v1/accounts", { currency: "TRY" });
  $(`iban-${name}`).textContent = data.iban.replace(/(.{4})(?=.)/g, "$1 ");
  return { token: access, ...data };
}

async function start() {
  const [ayse, mehmet, teller, auditor] = await Promise.all([
    open("ayse"), open("mehmet"), token("gise", "teller"), token("denetci", "auditor")]);
  bank = { ayse, mehmet, teller, auditor };
  await call(teller, "POST", `api/v1/accounts/${ayse.id}/deposits`, { amount: 1000, description: "Başlangıç parası" }, newKey());
  $("result").hidden = true;
}

const send = (amount, key = newKey()) => call(bank.ayse.token, "POST", "api/v1/transfers", {
  fromAccountId: bank.ayse.id, toIban: bank.mehmet.iban, amount, currency: "TRY" }, key);

async function refresh() {
  for (const name of ["ayse", "mehmet"]) {
    const { data } = await call(bank[name].token, "GET", `api/v1/accounts/${bank[name].id}`);
    bank[name].balance = data.balance;
    $(`balance-${name}`).textContent = lira(data.balance);
  }
  const { data } = await call(bank.ayse.token, "GET", `api/v1/accounts/${bank.ayse.id}/statement?limit=10`);
  $("statement").replaceChildren(...data.lines.map(line => {
    const row = document.createElement("tr");
    for (const text of [types[line.type], lira(line.amount), lira(line.balanceAfter)]) {
      row.insertCell().textContent = text;
    }
    return row;
  }));
}

function show(title, text, good = true) {
  $("result").hidden = false;
  $("result").className = good ? "" : "bad";
  $("result-title").textContent = title;
  $("result-text").textContent = text;
}

const refused = result => show("Gönderilmedi", reasons[result.data.code] ?? "Bu transfer kabul edilmedi.", false);
const amount = () => $("amount").valueAsNumber;

async function run(action) {
  const buttons = document.querySelectorAll("button");
  buttons.forEach(b => { b.disabled = true; });
  try {
    await action();
    await refresh();
  } catch (error) {
    show("Olmadı", error instanceof TypeError ? "Sunucuya ulaşılamadı." : error.message, false);
  } finally {
    buttons.forEach(b => { b.disabled = false; });
  }
}

$("send").addEventListener("submit", event => {
  event.preventDefault();
  run(async () => {
    const result = await send(amount());
    result.ok ? show("Gönderildi", `${lira(amount())} Mehmet'in hesabına geçti.`) : refused(result);
  });
});

$("repeat").addEventListener("click", () => $("send").reportValidity() && run(async () => {
  const key = newKey();
  const results = [await send(amount(), key), await send(amount(), key), await send(amount(), key)];
  if (!results[0].ok) return refused(results[0]);
  const transfers = new Set(results.map(r => r.data.id)).size;
  show(`3 istek gitti, para ${transfers} kez çıktı`,
    `Üç istek de aynı anahtarı taşıyordu. Sistem tekrarları tanıdı ve ${lira(amount())} yalnızca ${transfers} kez gönderildi.`, transfers === 1);
}));

$("storm").addEventListener("click", () => $("send").reportValidity() && run(async () => {
  const before = bank.ayse.balance;
  const results = await Promise.all(Array.from({ length: 50 }, () => send(amount())));
  const passed = results.filter(r => r.ok).length;
  show(`50 istekten ${passed} tanesi geçti`,
    `Ayşe'nin ${lira(before)} parası vardı, her istek ${lira(amount())} istedi. ${50 - passed} istek reddedildi, hesap eksiye düşmedi.`);
}));

$("audit").addEventListener("click", () => run(async () => {
  const { data } = await call(bank.auditor, "GET", "api/v1/reconciliation");
  data.isBalanced
    ? show("Hesaplar tutuyor", "Bütün bakiyeler defterdeki kayıtlarla kuruşu kuruşuna aynı. Kaybolan ya da fazladan çıkan para yok.")
    : show("Fark bulundu", "Bazı bakiyeler defterle uyuşmuyor.", false);
}));

$("restart").addEventListener("click", () => run(start));
run(start);
