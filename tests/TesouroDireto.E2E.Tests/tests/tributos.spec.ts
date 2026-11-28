import { test, expect } from "@playwright/test";
import { navigateTo } from "./helpers";

// O site do E2E roda sem Google: ninguem loga. A pagina /tributos e exclusiva
// de Admin, entao aqui provamos (a) que o anonimo nao a ve e (b) a regra real
// na API do stack. O fluxo logado como admin e coberto por bUnit.
const API = process.env.API_URL ?? "http://localhost:5000";
const TRIBUTOS_URL = `${API}/v1/configuracoes/tributos`;
const API_KEY = "CHANGE-ME-IN-PRODUCTION";
const ADMIN_SUB = "e2e-admin-sub";

test.describe("Tributos Page (anonimo)", () => {
  test("anonimo em /tributos nao ve a tabela nem o botao e nao recebe 500", async ({
    page,
  }) => {
    const response = await page.goto("/tributos");
    expect(response).not.toBeNull();
    expect(response!.status()).toBeLessThan(500);

    // Sem Google configurado, o challenge de /tributos cai em /auth/login, que
    // redireciona para a home: o anonimo termina fora da pagina protegida.
    await expect(page).toHaveURL(/\/$/);
    expect(new URL(page.url()).pathname).toBe("/");
    await expect(page.locator("h1")).not.toHaveText("Tributos");
    await expect(page.locator("[data-testid='tabela-tributos']")).toHaveCount(0);
    await expect(page.locator("button#novo-tributo")).toHaveCount(0);
    await expect(page.locator("[data-testid='btn-editar']")).toHaveCount(0);
  });

  test("menu nao mostra link de tributos para anonimo", async ({ page }) => {
    await navigateTo(page, "/");
    await expect(page.locator("nav")).toBeVisible();
    await expect(page.locator("[data-testid='nav-tributos']")).toHaveCount(0);
    await expect(page.locator("nav a[href='tributos']")).toHaveCount(0);
  });
});

test.describe("API /v1/configuracoes/tributos (regra de admin)", () => {
  const headers = { "X-Api-Key": API_KEY };

  const corpo = (nome: string) => ({
    nome,
    baseCalculo: "Rendimento",
    tipoCalculo: "AliquotaFixa",
    faixas: [{ diasMin: 0, diasMax: 999, aliquota: 10 }],
    ordem: 99,
    cumulativo: false,
  });

  test("GET segue aberto (200)", async ({ request }) => {
    const res = await request.get(TRIBUTOS_URL, { headers });
    expect(res.status()).toBe(200);
  });

  test("POST sem X-Acting-User-Sub devolve 403", async ({ request }) => {
    const res = await request.post(TRIBUTOS_URL, {
      headers,
      data: corpo(`E2E Tax ${Date.now()}`),
    });
    expect(res.status()).toBe(403);
  });

  test("POST com X-Acting-User-Sub de admin devolve 201", async ({ request }) => {
    const res = await request.post(TRIBUTOS_URL, {
      headers: { ...headers, "X-Acting-User-Sub": ADMIN_SUB },
      data: corpo(`E2E Tax ${Date.now()}`),
    });
    expect(res.status(), await res.text()).toBe(201);
  });
});
