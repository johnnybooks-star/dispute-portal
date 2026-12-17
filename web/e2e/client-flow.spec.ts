import { expect, test } from '@playwright/test'
import { expectNoAccessibilityViolations } from './accessibility.ts'

// The client's journey through the real screens, with an accessibility check on each one. All data is fictional.

test('transactions say what can be disputed, until when, and why not', async ({ page }) => {
  await page.goto('/#/transactions')

  await expect(page.getByRole('heading', { name: 'Transactions' })).toBeVisible()
  await expect(page.getByText('Signed in as Thandiwe (demo client)')).toBeVisible()
  await expect(page.getByText("This transaction hasn't cleared yet.")).toBeVisible()
  await expect(page.getByText('Debit orders can be disputed online for up to 60 days.', { exact: false })).toBeVisible()
  await expect(page.getByText("We've already made a decision on this transaction", { exact: false }).first()).toBeVisible()
  await expect(page.getByRole('link', { name: /^Dispute Mzansi Online Store/ }).first()).toBeVisible()

  await expectNoAccessibilityViolations(page)
})

test('a client lodges a dispute, marks it urgent and sees the date it will be resolved by', async ({ page }) => {
  await page.goto('/#/dispute-form/TXN-D001-0104')
  await expect(page.getByRole('heading', { name: 'Dispute a transaction' })).toBeVisible()
  await expectNoAccessibilityViolations(page)

  // Pressing Lodge too early says what is missing, next to each field, and sends nothing.
  await page.getByRole('button', { name: 'Lodge dispute' }).click()
  await expect(page.getByText('Please choose what went wrong.')).toBeVisible()
  await expect(page.getByText('Please tell us a little about what happened.')).toBeVisible()
  await expect(page.getByLabel('Tell us what happened')).toHaveAttribute('aria-invalid', 'true')
  await expectNoAccessibilityViolations(page)

  await page.getByLabel("I cancelled, but I'm still being charged").check()
  await page.getByLabel('Tell us what happened').fill('I cancelled my StreamFlix subscription last month.')
  await page.getByLabel("I can't cover essentials", { exact: false }).check()
  await page.getByRole('button', { name: 'Lodge dispute' }).click()

  await expect(page.getByText("We'll resolve this by")).toBeVisible()
  await expect(page.getByText("Thank you, we've received your dispute. Your reference is DSP-", { exact: false })).toBeFocused()
  await expect(page.getByText('Urgent', { exact: true })).toBeVisible()

  // The date comes with its reason, one tap away.
  await page.getByText('Why this date?').click()
  await expect(page.getByText('because we confirm your cancellation with the merchant', { exact: false })).toBeVisible()
  await expect(page.getByText('we deal with it first', { exact: false })).toBeVisible()
  await expect(page.getByText('We received your dispute')).toBeVisible()
  await expect(page.getByText('DSP-', { exact: false }).first()).toBeVisible()
  await expectNoAccessibilityViolations(page)

  // The transaction now links to the open dispute instead of offering another one.
  await page.getByRole('link', { name: 'Transactions' }).click()
  await expect(page.getByRole('link', { name: /Disputed: view DSP-/ }).first()).toBeVisible()
})

test('rules the client breaks are explained before anything is sent', async ({ page }) => {
  await page.goto('/#/dispute-form/TXN-D001-0111')
  await page.getByLabel('I was charged the wrong amount').check()
  await page.getByLabel('Tell us what happened').fill('The till rang up the wrong total.')

  // More than the transaction amount is refused in the form itself.
  await page.getByLabel("Amount you're disputing (R)").fill('5000')
  await expect(page.getByText('Please enter an amount from R', { exact: false })).toBeVisible()

  // The amount can be typed the ways people write it; each is read correctly, never guessed.
  for (const typed of ['R 842,50', '842.50', '1,234.56', '1 234,56']) {
    await page.getByLabel("Amount you're disputing (R)").fill(typed)
    const tooMuch = typed.startsWith('1')
    await expect(page.getByText('Please enter an amount from R', { exact: false })).toHaveCount(tooMuch ? 1 : 0)
  }
  await page.getByLabel("Amount you're disputing (R)").fill('5000')
  await page.getByRole('button', { name: 'Lodge dispute' }).click()
  await expect(page.getByRole('heading', { name: 'Dispute a transaction' })).toBeVisible()
  await expect(page.getByLabel("Amount you're disputing (R)")).toBeFocused()
})

test('a dropped connection says so in plain words and offers to try again', async ({ page }) => {
  await page.route('**/api/v1/disputes?view=active', (route) => route.abort('internetdisconnected'))
  await page.goto('/#/disputes/active')
  await expect(page.getByText("We couldn't reach our service. Please check your connection and try again.")).toBeVisible()
  await expect(page.getByText('Failed to fetch')).toBeHidden()

  await page.unroute('**/api/v1/disputes?view=active')
  await page.getByRole('button', { name: 'Try again' }).click()
  await expect(page.getByRole('link', { name: /City Parking/ })).toBeVisible()
})

test('choosing the scam reason tells the client what to do straight away', async ({ page }) => {
  await page.goto('/#/dispute-form/TXN-D001-0106')
  await page.getByLabel('I was tricked into paying someone').check()

  await expect(page.getByText('If you were tricked into paying, act quickly')).toBeVisible()
  await expectNoAccessibilityViolations(page)
})

test('withdrawing takes a second, deliberate step', async ({ page }) => {
  await page.goto('/#/dispute-form/TXN-D001-0105')
  await page.getByLabel("The ATM didn't give me my cash").check()
  await page.getByLabel('Tell us what happened').fill('The ATM showed an error and no cash came out.')
  await page.getByRole('button', { name: 'Lodge dispute' }).click()
  await expect(page.getByText("We'll resolve this by")).toBeVisible()

  await page.getByRole('button', { name: 'Withdraw this dispute' }).click()
  await expect(page.getByText("Are you sure you'd like to withdraw this dispute?", { exact: false })).toBeVisible()
  await page.getByRole('button', { name: 'Yes, withdraw' }).click()

  await expect(page.getByText('You withdrew the dispute')).toBeVisible()
  await expect(page.getByText('You can lodge it again', { exact: false }).first()).toBeVisible()
})

test('the history shows a final decision with the reasons and the ombud', async ({ page }) => {
  await page.goto('/#/disputes/history')
  await expect(page.getByRole('heading', { name: 'My disputes' })).toBeVisible()
  await expectNoAccessibilityViolations(page)

  await page.getByRole('link', { name: /Petrol Express/ }).click()
  await expect(page.getByRole('heading', { name: 'Your dispute so far' })).toBeVisible()
  await expect(page.getByText('What we looked at').first()).toBeVisible()
  await expect(page.getByText('National Financial Ombud Scheme', { exact: false }).first()).toBeVisible()
  await expectNoAccessibilityViolations(page)
})

test('a malformed link opens a screen instead of a blank page', async ({ page }) => {
  await page.goto('/#/dispute/%E0%A4%A')
  await expect(page.getByRole('heading', { name: 'My disputes' })).toBeVisible()
})

test('keyboard users can skip straight to the content without leaving the screen', async ({ page }) => {
  await page.goto('/#/disputes/history')
  await expect(page.getByRole('heading', { name: 'My disputes' })).toBeVisible()
  await page.keyboard.press('Tab')

  const skip = page.getByRole('link', { name: 'Skip to content' })
  await expect(skip).toBeFocused()
  await skip.press('Enter')

  await expect(page.locator('main')).toBeFocused()
  await expect(page).toHaveURL(/#\/disputes\/history$/)
})

test('a lodging whose response was lost can be sent again without lodging twice', async ({ page }) => {
  await page.goto('/#/dispute-form/TXN-D001-0103')
  await page.getByLabel('I was charged twice').check()
  await page.getByLabel('Tell us what happened').fill('The same order went through twice.')

  // The first attempt reaches the server and lodges the dispute, but its response never reaches the browser, as on
  // a connection that drops at the wrong moment. Every attempt's Idempotency-Key is recorded.
  const keys: string[] = []
  await page.route('**/api/v1/disputes', async (route) => {
    if (route.request().method() !== 'POST') return route.continue()
    keys.push(route.request().headers()['idempotency-key'] ?? '')
    if (keys.length === 1) {
      await route.fetch()
      return route.abort('connectionreset')
    }
    return route.continue()
  })

  await page.getByRole('button', { name: 'Lodge dispute' }).click()
  await expect(page.getByRole('button', { name: 'Lodge dispute' })).toBeEnabled()

  // The client presses the button again and lands on the dispute the first attempt created.
  await page.getByRole('button', { name: 'Lodge dispute' }).click()
  await expect(page.getByText("We'll resolve this by")).toBeVisible()

  // The system has already found the matching payment, before a consultant looks at the dispute.
  await expect(page.getByText('We checked your transactions')).toBeVisible()
  await expect(page.getByText('We found another payment for the same amount to Mzansi Online Store', { exact: false })).toBeVisible()

  expect(keys).toHaveLength(2)
  expect(keys[0]).toMatch(/^[0-9a-f-]{36}$/)
  expect(keys[1]).toBe(keys[0])

  const active = await (await page.request.get('/api/v1/disputes?view=active')).json()
  expect(active.filter((d: { transactionId: string }) => d.transactionId === 'TXN-D001-0103')).toHaveLength(1)
})

test('words that fit another reason better get a kind suggestion, and the client decides', async ({ page }) => {
  await page.goto('/#/dispute-form/TXN-D001-0111')
  await page.getByLabel("I didn't make or authorise this payment").check()
  await page.getByLabel('Tell us what happened').fill('I cancelled this but they still charge me every month.')
  await page.getByRole('button', { name: 'Lodge dispute' }).click()

  // Nothing is lodged yet: the client is asked, kindly, whether another reason fits better.
  await expect(page.getByText('Does this reason fit?')).toBeVisible()
  await expect(page.getByText('If your choice is right, you can keep it.', { exact: false })).toBeVisible()
  await expectNoAccessibilityViolations(page)

  await page.getByRole('button', { name: `Use "I cancelled, but I'm still being charged"` }).click()
  await expect(page.getByLabel("I cancelled, but I'm still being charged")).toBeChecked()
  await expect(page.getByText('Does this reason fit?')).toBeHidden()
})

test('a declined dispute offers the appeal date instead of a resolution promise', async ({ page }) => {
  await page.goto('/#/disputes/active')
  await page.getByRole('link', { name: /Coastal Airlines/ }).click()
  await expect(page.getByText('If you\'d like us to look again, you can appeal until', { exact: false })).toBeVisible()
  await expect(page.getByText("We'll resolve this by")).toBeHidden()
  await expect(page.getByRole('heading', { name: 'Ask us to look again' })).toBeVisible()
  await expectNoAccessibilityViolations(page)
})

test('an answer being typed survives the dispute changing underneath it', async ({ page }) => {
  await page.goto('/#/disputes/active')
  await page.getByRole('link', { name: /Kasi Gym/ }).click()
  await expect(page.getByText('Could you tell us the date you cancelled', { exact: false }).first()).toBeVisible()

  const answer = 'I cancelled on 3 October by email to the branch manager.'
  await page.getByLabel('Your answer').fill(answer)

  // The first send finds the dispute changed (as if a consultant updated it at that moment); the page reloads the
  // latest version and the client's text must still be there.
  let refused = false
  await page.route('**/answer', async (route) => {
    if (refused) return route.continue()
    refused = true
    return route.fulfill({
      status: 412,
      contentType: 'application/problem+json',
      body: JSON.stringify({ title: 'Your dispute was updated', detail: 'Please check it and try again.', status: 412 }),
    })
  })
  await page.getByRole('button', { name: 'Send answer' }).click()
  await expect(page.getByText('Please check it and try again.')).toBeVisible()
  await expect(page.getByLabel('Your answer')).toHaveValue(answer)

  await page.getByRole('button', { name: 'Send answer' }).click()
  await expect(page.getByText("Thank you, we've sent your answer.", { exact: false })).toBeFocused()
  await expect(page.getByText('Thank you for your answer')).toBeVisible()
})

test('a client adds a receipt to their dispute and can download exactly what they added', async ({ page }) => {
  await page.goto('/#/dispute-form/TXN-D001-0112')
  await page.getByLabel("I didn't receive what I paid for").check()
  await page.getByLabel('Tell us what happened').fill('The shop never delivered the order. I have the receipt.')
  await page.getByRole('button', { name: 'Lodge dispute' }).click()
  await expect(page.getByRole('heading', { name: 'Your documents' })).toBeVisible()
  await expectNoAccessibilityViolations(page)

  // A file of the wrong kind is explained at once, before anything is sent.
  await page.getByLabel('Add a document', { exact: false }).setInputFiles({ name: 'notes.txt', mimeType: 'text/plain', buffer: Buffer.from('hello') })
  await expect(page.getByRole('alert')).toContainText('PDF, or a photo or screenshot')
  await expect(page.getByRole('button', { name: 'Add document' })).toBeDisabled()

  // A real PNG: its first bytes are what the server checks, not the name.
  const png = Buffer.from([
    0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 7, 7, 7,
    0, 0, 0, 0, 0x49, 0x45, 0x4e, 0x44, 0xae, 0x42, 0x60, 0x82, // IEND: where every PNG ends
  ])
  await page.getByLabel('Add a document', { exact: false }).setInputFiles({ name: 'till slip.png', mimeType: 'image/png', buffer: png })
  await page.getByRole('button', { name: 'Add document' }).click()

  await expect(page.getByText("We've added till slip.png to your dispute.")).toBeVisible()
  // Adding a document does not hide the confirmation that the dispute was lodged, and the page keeps saying what the
  // bank now holds, so the client can see that everything they did has reached us.
  await expect(page.getByText("Thank you, we've received your dispute. Your reference is DSP-", { exact: false })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'What we have from you' })).toBeVisible()
  await expect(page.getByText('1 supporting document sent with it')).toBeVisible()
  const link = page.getByRole('link', { name: 'till slip.png' })
  await expect(link).toBeVisible()
  await expect(page.getByText('You can add 4 more.', { exact: false })).toBeVisible()
  await expect(page.getByText('You added a document')).toBeVisible()
  await expectNoAccessibilityViolations(page)

  const download = await page.request.get((await link.getAttribute('href')) ?? '')
  expect(download.status()).toBe(200)
  expect(download.headers()['content-disposition']).toContain('attachment')
  expect(Buffer.from(await download.body()).equals(png)).toBe(true)
})

