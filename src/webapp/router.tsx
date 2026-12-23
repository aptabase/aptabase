import { AppsProvider } from "@features/apps";
import { AuthProvider } from "@features/auth";
import { createBrowserRouter } from "react-router-dom";
import { Toaster } from "sonner";
import { AuthenticationLayout, ConsoleLayout } from "./layout";

const router = createBrowserRouter([
  {
    path: "/auth",
    element: <AuthenticationLayout />,
    children: [
      {
        index: true,
        lazy: () => import("./features/auth/LoginPage"),
      },
      {
        path: "register",
        lazy: () => import("./features/auth/RegisterPage"),
      },
    ],
  },
  {
    // Outside the console layout: no sidebar, and the page handles being signed out itself
    path: "/oauth/consent",
    element: <AuthenticationLayout />,
    children: [
      {
        index: true,
        lazy: () => import("./features/oauth/ConsentPage"),
      },
    ],
  },
  {
    path: "/",
    element: (
      <>
        <AuthProvider>
          <AppsProvider>
            <ConsoleLayout />
          </AppsProvider>
        </AuthProvider>
        <Toaster className="hidden lg:block" position="top-right" />
        <Toaster className="block lg:hidden" position="bottom-center" />
      </>
    ),
    children: [
      {
        index: true,
        lazy: () => import("./features/analytics/HomePage"),
      },
      {
        path: "/:id",
        lazy: () => import("./features/analytics/DashboardPage"),
      },
      {
        path: "/:id/live/:sessionId",
        lazy: () => import("./features/analytics/LiveSessionDetailsPage"),
      },
      {
        path: "/:id/live",
        lazy: () => import("./features/analytics/LiveViewPage"),
      },
      {
        path: "/:id/sessions",
        lazy: () => import("./features/analytics/UserSessionsPage"),
      },
      {
        path: "/:id/errors",
        lazy: () => import("./features/analytics/ErrorsPage"),
      },
      {
        path: "/:id/instructions",
        lazy: () => import("./features/apps/InstructionsPage"),
      },
      {
        path: "/:id/export",
        lazy: () => import("./features/export/ExportPage"),
      },
      {
        path: "/:id/settings",
        lazy: () => import("./features/apps/SettingsPage"),
      },
      {
        path: "/billing",
        lazy: () => import("./features/billing/BillingPage"),
      },
      {
        path: "/passkeys",
        lazy: () => import("./features/auth/PasskeysPage"),
      },
      {
        path: "/connected-apps",
        lazy: () => import("./features/oauth/ConnectedAppsPage"),
      },
    ],
  },
  {},
]);

export default router;
