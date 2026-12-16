import { expect, type Page, test } from '@playwright/test'
import { expectNoAccessibilityViolations } from './accessibility.ts'

// The staff workbench with the client on the other side: a large claim goes from lodged, to a question and answer,
// to upheld by a consultant, approved by a supervisor and paid back. All people and data are fictional.

/** Moves within the app without reloading it, because the chosen staff persona lives in memory only. */
async function go(page: Page, hash: string) {
  await page.evaluate((to) => {
    window.location.hash = to
  }, hash)
}

async function workAs(page: Page, name: 'Lerato' | 'Sipho' | 'Johan') {
  await go(page, '#/staff')
  const switchPerson = page.getByRole('button', { name: 'Switch person' })
  if (await switchPerson.isVisible()) await switchPerson.click()
  await page.getByRole('button', { name: new RegExp(`^${name}`) }).click()
  await expect(page.getByText(`Signed in as ${name}`)).toBeVisible()
}

test('the workbench asks who you are working as, and nothing else, until you choose', async ({ page }) => {
  await page.goto('/#/staff')

  await expect(page.getByRole('heading', { name: 'Who are you working as?' })).toBeVisible()
  await expect(page.getByText('Demo environment', { exact: false }).first()).toBeVisible()
  await expectNoAccessibilityViolations(page)
})

test('a large credit is upheld by a consultant, approved by a supervisor and paid back', async ({ page }) => {
  // The client lodges a claim over the approval threshold.
  await page.goto('/#/dispute-form/TXN-D001-0106')
  await page.getByLabel('I was tricked into paying someone').check()
  await page.getByLabel('Tell us what happened').fill('Someone posing as my landlord sent new banking details and I paid the rent there.')
  await page.getByRole('button', { name: 'Lodge dispute' }).click()
  await expect(page.getByText("We'll resolve this by")).toBeVisible()

  // Lerato picks it up from the queue.
  await workAs(page, 'Lerato')
  await expect(page.getByRole('heading', { name: 'Work queue' })).toBeVisible()
  await expectNoAccessibilityViolations(page)
  await page.getByRole('region', { name: /Waiting to be picked up/ }).getByRole('link', { name: /Payment to N\. Mokoena/ }).click()
  await page.getByRole('button', { name: 'Work on this case' }).click()
  await expect(page.getByText("It's yours.", { exact: false })).toBeFocused()
  await expect(page.getByText('Upholding this asks a supervisor to approve the credit', { exact: false })).toBeVisible()
  await expect(page.getByText('Someone posing as my landlord', { exact: false })).toBeVisible()
  await expectNoAccessibilityViolations(page)

  // She asks the client a question.
  await page.getByLabel('Your question, in plain words').fill('Do you still have the message with the new banking details?')
  await page.getByRole('button', { name: 'Send question' }).click()
  await expect(page.getByText('Sent. The client has 10 days to answer', { exact: false })).toBeFocused()
  const caseAddress = await page.evaluate(() => window.location.hash)

  // The client answers.
  await go(page, '#/disputes/active')
  await page.getByRole('link', { name: /Payment to N\. Mokoena/ }).click()
  await expect(page.getByText('Do you still have the message with the new banking details?').first()).toBeVisible()
  await page.getByLabel('Your answer').fill('Yes, I can send a screenshot of the email.')
  await page.getByRole('button', { name: 'Send answer' }).click()
  await expect(page.getByText("Thank you, we've sent your answer.", { exact: false })).toBeFocused()

  // Lerato upholds it; she can't approve her own credit.
  await workAs(page, 'Lerato')
  await go(page, caseAddress)
  await expect(page.getByText('Yes, I can send a screenshot of the email.')).toBeVisible()
  await page.getByRole('button', { name: 'Uphold the dispute' }).click()
  await expect(page.getByText('Upheld. A supervisor will approve the credit.')).toBeFocused()
  await expect(page.getByText('Waiting for a supervisor to approve the credit.')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Approve the credit' })).toHaveCount(0)

  // Johan approves it, and records the money going back.
  await workAs(page, 'Johan')
  await page.getByRole('region', { name: /Credits to approve/ }).getByRole('link', { name: /Payment to N\. Mokoena/ }).click()
  await expectNoAccessibilityViolations(page)
  await page.getByRole('button', { name: 'Approve the credit' }).click()
  await expect(page.getByText('Approved. The client is told the money is on its way back.')).toBeFocused()
  await page.getByRole('button', { name: 'We reversed it' }).click()
  await expect(page.getByText('Recorded and closed.')).toBeFocused()

  // The client sees it resolved in their history.
  await go(page, '#/disputes/history')
  await page.getByRole('link', { name: /Payment to N\. Mokoena/ }).click()
  await expect(page.getByText('This was resolved in your favour', { exact: false }).or(page.getByText('Closed', { exact: true })).first()).toBeVisible()
})
